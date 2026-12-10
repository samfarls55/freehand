using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Freehand.Abstractions;
using Microsoft.Win32.SafeHandles;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]

namespace Freehand.Speech;

// The pinned transcribe.cpp v0.4.1 ABI. One worker owns one sequential session.
internal sealed partial class GgmlTranscriber(string modelDirectory, ModelManifest model) : ITranscriber
{
    private static readonly float[] PreparationSamples = new float[AudioChunk.SampleRate];
    private SessionHandle? _session;
    // The last transcript decoded, prefix included.
    private string _heard = "";
    // Set to stop the run in flight between decoder steps; each transcription clears it.
    private volatile bool _abort;
    private GCHandle _self;
    private ParakeetHotwords? _hotwords;
    private SpeechPresenceDetector? _speechPresence;
    public bool IsReady => _session is { IsInvalid: false, IsClosed: false };

    public ValueTask<bool> LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsReady) return ValueTask.FromResult(true);
        var modelPath = Path.Combine(modelDirectory, model.Files[0].Name);
        if (!File.Exists(modelPath)) return ValueTask.FromResult(false);
        Native.BackendParamsInit(out var backends);
        backends.AllowedBackends = 5; // CPU and Vulkan only.
        Check(Native.InitBackends(ref backends));
        Native.LoadParamsInit(out var load);
        // AUTO probes discrete devices first within the allowed Vulkan/CPU
        // backends. Querying every adapter's live free-memory counter first
        // unnecessarily initializes the integrated GPU on this laptop.
        load.Backend = 0;
        Native.SessionParamsInit(out var session);
        session.Threads = 4;
        session.Context = model.DecoderContext;
        var encodedPath = Marshal.StringToCoTaskMemUTF8(modelPath);
        IntPtr pointer;
        try { Check(Native.Open(encodedPath, ref load, ref session, out pointer)); }
        finally { Marshal.FreeCoTaskMem(encodedPath); }
        _session = new SessionHandle(pointer);
        _self = GCHandle.Alloc(this);
        // A static UnmanagedCallersOnly function and a GCHandle that lives as long as the session.
        unsafe { Native.SetAbortCallback(_session, &ShouldAbort, GCHandle.ToIntPtr(_self)); } // NOSONAR
        Native.DeviceInfoInit(out var info);
        Check(Native.DeviceGetInfo(Native.ModelDevice(Native.GetModel(_session)), ref info));
        if (info.DeviceType != 1 || Marshal.PtrToStringUTF8(info.Kind) != "vulkan")
        {
            _session.Dispose(); _session = null;
            throw new NoDiscreteGpuException();
        }
        // Keep the existing hint character boundary. Native token IDs come from
        // the selected GGUF's tokenizer, never from this validator.
        _hotwords = new ParakeetHotwords(Path.Combine(AppContext.BaseDirectory, ParakeetHotwords.VocabularyFile));
        if (model.VoiceActivityModel is { } detectorModel)
            _speechPresence = new SpeechPresenceDetector(Path.Combine(modelDirectory, detectorModel));
        // Prepare encoder/decoder pipelines while loading can overlap recording.
        // A short run avoids spending the cold-start budget on discarded audio;
        // native graphs rebuild for the actual request size.
        // Run directly: the speech-presence guard correctly rejects this input.
        // The result stays inside initialization; every user request resets state.
        _ = RunNative(_session, new float[AudioChunk.SampleRate], [], null, null, model.BreakPenalty, cancellationToken);
        return ValueTask.FromResult(true);
    }

    internal ValueTask PrepareAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = RunNative(_session ?? throw new InvalidOperationException("GPU model not ready"), PreparationSamples, [], null, null, model.BreakPenalty, cancellationToken);
        return ValueTask.CompletedTask;
    }

    public bool SupportsBiasPhrase(string phrase) => _hotwords?.Supports(phrase) == true;

    public ValueTask<string> TranscribeAsync(ReadOnlyMemory<float> samples,
        IReadOnlyList<string> biasPhrases, CancellationToken cancellationToken)
        => Transcribe(samples, biasPhrases, null, cancellationToken);

    public bool SupportsPrefix => true;

    public ValueTask<string> TranscribeAsync(ReadOnlyMemory<float> samples,
        IReadOnlyList<string> biasPhrases, string prefix, CancellationToken cancellationToken)
        => Transcribe(samples, biasPhrases, prefix, cancellationToken);

    private ValueTask<string> Transcribe(ReadOnlyMemory<float> samples,
        IReadOnlyList<string> biasPhrases, string? prefix, CancellationToken cancellationToken)
    {
        if (_session is null || samples.IsEmpty) return ValueTask.FromResult(string.Empty);
        cancellationToken.ThrowIfCancellationRequested();
        _abort = false;
        // A prefix means earlier audio of this recording held speech.
        if (string.IsNullOrEmpty(prefix) && _speechPresence?.ContainsSpeech(samples) == false) return ValueTask.FromResult(string.Empty);
        // What the last decode heard past this prefix is most likely what the model writes again, so
        // native checks it in one batch instead of writing it a token at a time.
        var start = prefix ?? "";
        var draft = _heard.Length > start.Length && _heard.StartsWith(start, StringComparison.Ordinal) ? _heard[start.Length..] : null;
        var text = Decode(_session, biasPhrases);
        // Qwen3-ASR reads the dictionary from its system message. On short audio it can
        // return that list instead of the speech, so recognize the segment again without it.
        if (EchoesVocabulary(text, biasPhrases)) text = Decode(_session, []);
        _heard = Joined(prefix, text);
        return ValueTask.FromResult(text);

        // The model can loop on repeated speech ("uh, uh, or, or"), more often when held back from
        // ending sentences. Native stops the loop and keeps one copy, but the audio after it goes
        // unheard: decode again without the penalty, then continue from what was heard so the model
        // picks up after the loop.
        string Decode(SessionHandle session, IReadOnlyList<string> bias)
        {
            var (heard, complete) = RunNative(session, samples, bias, prefix, draft, model.BreakPenalty, cancellationToken);
            if (!complete && model.BreakPenalty > 0) (heard, complete) = RunNative(session, samples, bias, prefix, draft, 0, cancellationToken);
            for (var tries = 0; !complete && tries < 3; tries++)
            {
                (var more, complete) = RunNative(session, samples, bias, Joined(prefix, heard), null, 0, cancellationToken);
                if (more.Length == 0) break;
                heard = Joined(heard, more);
            }
            return heard;
        }

        static string Joined(string? start, string next) => string.IsNullOrEmpty(start) ? next
            : next.Length == 0 || ".,?!;:".Contains(next[0]) ? start + next : start + " " + next;
    }

    /// <summary>True when two or more dictionary phrases appear back to back in the order they were sent.</summary>
    internal static bool EchoesVocabulary(string text, IReadOnlyList<string> phrases)
    {
        var words = Words(text);
        var terms = phrases.Select(Words).Where(t => t.Length > 0).ToArray();
        for (var start = 0; start < words.Length; start++)
        {
            int at = start, last = -1, run = 0;
            while (true)
            {
                var next = Array.FindIndex(terms, last + 1, t => words.AsSpan(at).StartsWith(t));
                if (next < 0) break;
                at += terms[next].Length; last = next; run++;
            }
            if (run >= 2) return true;
        }
        return false;
    }

    private static string[] Words(string value) => WordPattern().Matches(value.Normalize(NormalizationForm.FormC))
        .Select(m => m.Value.ToLowerInvariant()).ToArray();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordPattern();

    /// <summary>The transcript, and whether the decode reached the end of the audio rather than stopping on a loop or its budget.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Pinned owned PCM and fixed vocabulary buffers remain alive for the synchronous native ABI call; lengths are bounded by WorkerProtocol.")]
    private static unsafe (string Text, bool Complete) RunNative(SessionHandle session, ReadOnlyMemory<float> samples,
        IReadOnlyList<string> biasPhrases, string? prefix, string? draft, float breakPenalty, CancellationToken cancellationToken)
    {
        Native.RunParamsInit(out var run);
        run.Timestamps = 0;
        var phrases = new IntPtr[biasPhrases.Count];
        var forced = string.IsNullOrWhiteSpace(prefix) ? IntPtr.Zero : Marshal.StringToCoTaskMemUTF8(prefix.Normalize(NormalizationForm.FormC));
        var drafted = string.IsNullOrWhiteSpace(draft) ? IntPtr.Zero : Marshal.StringToCoTaskMemUTF8(draft.Normalize(NormalizationForm.FormC));
        bool complete;
        try
        {
            for (var i = 0; i < phrases.Length; i++)
            {
                var phrase = string.Join(' ', biasPhrases[i].Normalize(NormalizationForm.FormC)
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                phrases[i] = Marshal.StringToCoTaskMemUTF8(phrase);
            }
            using var pcm = samples.Pin();
            fixed (IntPtr* vocabulary = phrases)
            fixed (byte* language = "en\0"u8)
            {
                run.Vocabulary = (IntPtr)vocabulary;
                run.VocabularyCount = phrases.Length;
                run.Language = (IntPtr)language;
                run.Prefix = forced;
                run.BreakPenalty = breakPenalty;
                run.Draft = drafted;
                var status = Native.Run(session, pcm.Pointer, samples.Length, ref run);
                complete = status is not (OutputTruncated or OutputRepetition);
                if (complete && status != Aborted) Check(status);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return (Marshal.PtrToStringUTF8(Native.FullText(session))?.Trim() ?? string.Empty, complete);
        }
        finally
        {
            foreach (var phrase in phrases) Marshal.FreeCoTaskMem(phrase);
            Marshal.FreeCoTaskMem(forced);
            Marshal.FreeCoTaskMem(drafted);
        }
    }

    public ValueTask DisposeAsync()
    {
        _speechPresence?.Dispose();
        _speechPresence = null;
        _session?.Dispose();
        _session = null;
        if (_self.IsAllocated) _self.Free();
        _hotwords = null;
        return ValueTask.CompletedTask;
    }

    private const int Aborted = 13, OutputTruncated = 18, OutputRepetition = 19;

    /// <inheritdoc />
    /// <remarks>An aborted run keeps the text it wrote, which still serves as the next draft.</remarks>
    public ValueTask AbortPassAsync()
    {
        _abort = true;
        return ValueTask.CompletedTask;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static byte ShouldAbort(IntPtr self) => ((GgmlTranscriber)GCHandle.FromIntPtr(self).Target!)._abort ? (byte)1 : (byte)0;

    private static void Check(int status)
    {
        if (status != 0) throw new InvalidOperationException("Native recognition failed: " + Marshal.PtrToStringUTF8(Native.StatusString(status)));
    }

    private sealed class SessionHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal SessionHandle(IntPtr pointer) : base(true) => SetHandle(pointer);
        protected override bool ReleaseHandle() { Native.SessionFree(handle); return true; }
    }

    private static class Native
    {
        private const string Library = "transcribe";
        [StructLayout(LayoutKind.Sequential)] internal struct BackendParams { internal ulong Size; internal IntPtr ArtifactDirectory; internal uint AllowedBackends; }
        [StructLayout(LayoutKind.Sequential)] internal struct LoadParams { internal ulong Size; internal int Backend; internal IntPtr Device; internal byte NoMmap; }
        [StructLayout(LayoutKind.Sequential)] internal struct SessionParams { internal ulong Size; internal int Threads, KvType, Context; }
        [StructLayout(LayoutKind.Sequential)] internal struct DeviceInfo { internal ulong Size; internal IntPtr Name, Description, Kind, Id; internal ulong Total, Free; internal int DeviceType; }
        [StructLayout(LayoutKind.Sequential)] internal struct RunParams
        {
            internal ulong Size;
            internal int Task, Timestamps, Pnc, Itn, Diarize;
            internal IntPtr Language, TargetLanguage;
            internal byte KeepSpecialTags;
            internal IntPtr Family;
            internal int Drafts;
            internal IntPtr Vocabulary;
            internal int VocabularyCount;
            internal IntPtr Prompt, Prefix;
            internal float BreakPenalty;
            internal IntPtr Draft;
        }
        [DllImport(Library, EntryPoint = "transcribe_backend_init_params_init", CallingConvention = CallingConvention.Cdecl)] internal static extern void BackendParamsInit(out BackendParams p);
        [DllImport(Library, EntryPoint = "transcribe_init_backends_ex", CallingConvention = CallingConvention.Cdecl)] internal static extern int InitBackends(ref BackendParams p);
        [DllImport(Library, EntryPoint = "transcribe_model_load_params_init", CallingConvention = CallingConvention.Cdecl)] internal static extern void LoadParamsInit(out LoadParams p);
        [DllImport(Library, EntryPoint = "transcribe_session_params_init", CallingConvention = CallingConvention.Cdecl)] internal static extern void SessionParamsInit(out SessionParams p);
        [DllImport(Library, EntryPoint = "transcribe_run_params_init", CallingConvention = CallingConvention.Cdecl)] internal static extern void RunParamsInit(out RunParams p);
        [DllImport(Library, EntryPoint = "transcribe_device_info_init", CallingConvention = CallingConvention.Cdecl)] internal static extern void DeviceInfoInit(out DeviceInfo p);
        [DllImport(Library, EntryPoint = "transcribe_device_get_info", CallingConvention = CallingConvention.Cdecl)] internal static extern int DeviceGetInfo(IntPtr device, ref DeviceInfo info);
        [DllImport(Library, EntryPoint = "transcribe_get_model", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr GetModel(SessionHandle session);
        [DllImport(Library, EntryPoint = "transcribe_model_device", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr ModelDevice(IntPtr model);
        [DllImport(Library, EntryPoint = "transcribe_open", CallingConvention = CallingConvention.Cdecl)] internal static extern int Open(IntPtr path, ref LoadParams load, ref SessionParams session, out IntPtr result);
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Pinned owned PCM and fixed vocabulary buffers remain alive for the synchronous native ABI call; lengths are bounded by WorkerProtocol.")]
        [DllImport(Library, EntryPoint = "transcribe_run", CallingConvention = CallingConvention.Cdecl)] internal static extern unsafe int Run(SessionHandle session, void* samples, int count, ref RunParams p);
        [DllImport(Library, EntryPoint = "transcribe_set_abort_callback", CallingConvention = CallingConvention.Cdecl)] internal static extern unsafe void SetAbortCallback(SessionHandle session, delegate* unmanaged[Cdecl]<IntPtr, byte> callback, IntPtr userData); // NOSONAR: a function pointer is the native ABI's callback type
        [DllImport(Library, EntryPoint = "transcribe_full_text", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr FullText(SessionHandle session);
        [DllImport(Library, EntryPoint = "transcribe_session_free", CallingConvention = CallingConvention.Cdecl)] internal static extern void SessionFree(IntPtr session);
        [DllImport(Library, EntryPoint = "transcribe_status_string", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr StatusString(int status);
    }
}

/// <summary>A GPU model found no discrete Vulkan device. It never runs on the CPU instead.</summary>
internal sealed class NoDiscreteGpuException() : InvalidOperationException("A discrete Vulkan GPU is required for this model.");
