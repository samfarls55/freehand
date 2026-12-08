using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace Freehand.Core;

/// <summary>
/// A small ELECTRA token classifier that marks the words of a transcript cleanup can delete: fillers, stutters,
/// false starts and self-corrections. It only proposes deletions; <see cref="Apply"/> keeps a deletion only when the
/// surrounding words show it is safe, so meaning stays intact. Ported from <c>tools/Freehand.CleanupTagger/tag_eval.py</c>.
/// A version 2 model also predicts the mark that should follow each word, which <see cref="RepairAndApply"/> uses to
/// remove sentence breaks the speech model wrote at pauses, before deleting.
/// </summary>
public sealed class CleanupTagger
{
    private const int Hidden = 256, Embedding = 128, Heads = 4, HeadSize = Hidden / Heads, Intermediate = 1024, Layers = 12;
    private const int MaxTokens = 512;
    private const float LayerNormEpsilon = 1e-12f;
    private const string ResourceName = "Freehand.Core.cleanup-tagger.bin";

    private static readonly Lazy<CleanupTagger> BundledTagger = new(() =>
    {
        using var stream = typeof(CleanupTagger).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The cleanup model is missing from Freehand.Core.");
        return Load(stream);
    });

    private readonly Dictionary<string, float[]> _weights;
    private readonly Dictionary<string, int> _vocabulary;
    private readonly int _unknown, _classify, _separator;

    private CleanupTagger(Dictionary<string, float[]> weights, Dictionary<string, int> vocabulary)
    {
        _weights = weights;
        _vocabulary = vocabulary;
        _unknown = vocabulary["[UNK]"];
        _classify = vocabulary["[CLS]"];
        _separator = vocabulary["[SEP]"];
    }

    /// <summary>The model compiled into Freehand.Core, loaded once on first use.</summary>
    public static CleanupTagger Bundled => BundledTagger.Value;

    /// <summary>Reads the weights and vocabulary written by <c>work/lean/tagger/export_weights.py</c>.</summary>
    public static CleanupTagger Load(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("FHTG"u8) || reader.ReadInt32() is not (1 or 2))
            throw new InvalidDataException("Not a Freehand cleanup model.");
        var weights = new Dictionary<string, float[]>(StringComparer.Ordinal);
        var buffer = Array.Empty<byte>();
        for (var count = reader.ReadInt32(); count > 0; count--)
        {
            var name = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
            var size = 1;
            for (var rank = reader.ReadInt32(); rank > 0; rank--) size *= reader.ReadInt32();
            if (buffer.Length < size * 2) buffer = new byte[size * 2];
            stream.ReadExactly(buffer, 0, size * 2);
            var halves = MemoryMarshal.Cast<byte, Half>(buffer.AsSpan(0, size * 2));
            var values = new float[size];
            for (var i = 0; i < size; i++) values[i] = (float)halves[i];
            weights[name] = values;
        }
        var lines = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32())).Split('\n');
        var vocabulary = new Dictionary<string, int>(lines.Length, StringComparer.Ordinal);
        for (var i = 0; i < lines.Length; i++) vocabulary.TryAdd(lines[i], i);
        return new CleanupTagger(weights, vocabulary);
    }

    /// <summary>The marks the punctuation head predicts, in the order of its outputs.</summary>
    internal enum Mark { None, Comma, Break, Question }

    /// <summary>Whether this model has a punctuation head.</summary>
    internal bool HasPunctuation => _weights.ContainsKey("punctuation_classifier.weight");

    /// <summary>
    /// The lowest probability at which the punctuation head may change a word's mark. Only the evaluator changes it.
    /// </summary>
    internal static float PunctuationThreshold { get; set; } = 0.9f;

    /// <summary>The probability that cleanup should delete each whitespace-separated word.</summary>
    public float[] DeleteProbabilities(IReadOnlyList<string> words) => Predict(words).Delete;

    /// <summary>
    /// Per word, the delete probability and, with a punctuation head, the probability of each <see cref="Mark"/>
    /// following it (four values per word; empty without a head). One encoder pass serves both.
    /// </summary>
    internal (float[] Delete, float[] Marks) Predict(IReadOnlyList<string> words)
    {
        var (ids, firstPiece) = Encode(words);
        var (logits, marks) = Forward(ids);
        var delete = new float[words.Count];
        var probabilities = marks is null ? [] : new float[words.Count * 4];
        for (var w = 0; w < words.Count; w++)
        {
            var t = firstPiece[w];
            if (t < 0) continue;
            float keep = logits[t * 2], drop = logits[t * 2 + 1], top = MathF.Max(keep, drop);
            delete[w] = MathF.Exp(drop - top) / (MathF.Exp(keep - top) + MathF.Exp(drop - top));
            if (marks is null) continue;
            var row = marks.AsSpan(t * 4, 4);
            var highest = MathF.Max(MathF.Max(row[0], row[1]), MathF.Max(row[2], row[3]));
            var sum = 0f;
            for (var m = 0; m < 4; m++) sum += probabilities[w * 4 + m] = MathF.Exp(row[m] - highest);
            for (var m = 0; m < 4; m++) probabilities[w * 4 + m] /= sum;
        }
        return (delete, probabilities);
    }

    /// <summary>Token ids for one sequence, and the index of each word's first word piece (-1 when truncated).</summary>
    internal (int[] Ids, int[] FirstPiece) Encode(IReadOnlyList<string> words)
    {
        var ids = new List<int>(words.Count * 2) { _classify };
        var firstPiece = new int[words.Count];
        Array.Fill(firstPiece, -1);
        for (var w = 0; w < words.Count; w++)
        {
            var pieces = new List<int>();
            foreach (var token in PreTokenize(Normalize(words[w]))) WordPiece(token, pieces);
            if (pieces.Count == 0) continue;
            var room = MaxTokens - 1 - ids.Count;
            if (room <= 0) break;
            firstPiece[w] = ids.Count;
            ids.AddRange(pieces.Count <= room ? pieces : pieces.GetRange(0, room));
        }
        ids.Add(_separator);
        return ([.. ids], firstPiece);
    }

    // BERT normalizer: drop control characters, space out CJK, lowercase and strip accents.
    private static string Normalize(string word)
    {
        var text = new StringBuilder(word.Length);
        foreach (var rune in word.EnumerateRunes())
        {
            var c = rune.Value;
            if (c == 0 || c == 0xFFFD) continue;
            var category = Rune.GetUnicodeCategory(rune);
            if (c is '\t' or '\n' or '\r' || category == UnicodeCategory.SpaceSeparator) { text.Append(' '); continue; }
            if (category is UnicodeCategory.Control or UnicodeCategory.Format) continue;
            if (IsCjk(c)) text.Append(' ').Append(rune.ToString()).Append(' ');
            else text.Append(rune.ToString());
        }
        var decomposed = text.ToString().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var stripped = new StringBuilder(decomposed.Length);
        foreach (var rune in decomposed.EnumerateRunes())
            if (Rune.GetUnicodeCategory(rune) != UnicodeCategory.NonSpacingMark) stripped.Append(rune.ToString());
        return stripped.ToString();
    }

    private static bool IsCjk(int c) => c is >= 0x4E00 and <= 0x9FFF or >= 0x3400 and <= 0x4DBF or >= 0x20000 and <= 0x2A6DF
        or >= 0x2A700 and <= 0x2B73F or >= 0x2B740 and <= 0x2B81F or >= 0x2B820 and <= 0x2CEAF or >= 0xF900 and <= 0xFAFF
        or >= 0x2F800 and <= 0x2FA1F;

    // BERT pre-tokenizer: split on whitespace and make every punctuation character its own token.
    private static IEnumerable<string> PreTokenize(string text)
    {
        var current = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                if (current.Length > 0) { yield return current.ToString(); current.Clear(); }
            }
            else if (IsPunctuation(rune))
            {
                if (current.Length > 0) { yield return current.ToString(); current.Clear(); }
                yield return rune.ToString();
            }
            else current.Append(rune.ToString());
        }
        if (current.Length > 0) yield return current.ToString();
    }

    private static bool IsPunctuation(Rune rune) => rune.IsAscii && char.IsAsciiLetterOrDigit((char)rune.Value) is false
        && rune.Value is >= 33 and <= 126
        || Rune.GetUnicodeCategory(rune) is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation
            or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation
            or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;

    // Greedy longest-match WordPiece; a word that cannot be spelled becomes one [UNK].
    private void WordPiece(string token, List<int> pieces)
    {
        if (token.EnumerateRunes().Count() > 100) { pieces.Add(_unknown); return; }
        var found = new List<int>();
        var start = 0;
        while (start < token.Length)
        {
            var end = token.Length;
            var match = -1;
            while (start < end)
            {
                var piece = (start > 0 ? "##" : "") + token[start..end];
                if (_vocabulary.TryGetValue(piece, out var id)) { match = id; break; }
                end--;
                if (end > start && char.IsLowSurrogate(token[end])) end--;
            }
            if (match < 0) { pieces.Add(_unknown); return; }
            found.Add(match);
            start = end;
        }
        pieces.AddRange(found);
    }

    private float[] W(string name) => _weights[name];

    /// <summary>Keep/delete logits [tokens, 2] for one sequence, and mark logits [tokens, 4] when the model has a punctuation head.</summary>
    /// <remarks>Every layer reuses the same buffers, so one call allocates a few megabytes at most.</remarks>
    private (float[] Delete, float[]? Marks) Forward(int[] ids)
    {
        var n = ids.Length;
        var embedded = new float[n * Embedding];
        float[] words = W("electra.embeddings.word_embeddings.weight"), positions = W("electra.embeddings.position_embeddings.weight"),
            types = W("electra.embeddings.token_type_embeddings.weight");
        for (var t = 0; t < n; t++)
            for (var i = 0; i < Embedding; i++)
                embedded[t * Embedding + i] = words[ids[t] * Embedding + i] + positions[t * Embedding + i] + types[i];
        LayerNorm(embedded, n, Embedding, "electra.embeddings.LayerNorm");
        float[] x = new float[n * Hidden], q = new float[n * Hidden], k = new float[n * Hidden], v = new float[n * Hidden],
            context = new float[n * Hidden], attended = new float[n * Hidden], inner = new float[n * Intermediate];
        Linear(embedded, n, Embedding, Hidden, "electra.embeddings_project", x);
        var scale = 1f / MathF.Sqrt(HeadSize);
        for (var layer = 0; layer < Layers; layer++)
        {
            var p = $"electra.encoder.layer.{layer}.";
            Linear(x, n, Hidden, Hidden, p + "attention.self.query", q);
            Linear(x, n, Hidden, Hidden, p + "attention.self.key", k);
            Linear(x, n, Hidden, Hidden, p + "attention.self.value", v);
            Array.Clear(context);
            Parallel.For(0, n * Heads, job =>
            {
                int t = job / Heads, h = job % Heads;
                Span<float> scores = stackalloc float[n];
                var query = q.AsSpan(t * Hidden + h * HeadSize, HeadSize);
                var top = float.NegativeInfinity;
                for (var s = 0; s < n; s++)
                {
                    scores[s] = Dot(query, k.AsSpan(s * Hidden + h * HeadSize, HeadSize)) * scale;
                    top = MathF.Max(top, scores[s]);
                }
                var sum = 0f;
                for (var s = 0; s < n; s++) { scores[s] = MathF.Exp(scores[s] - top); sum += scores[s]; }
                var output = context.AsSpan(t * Hidden + h * HeadSize, HeadSize);
                for (var s = 0; s < n; s++)
                {
                    var weight = scores[s] / sum;
                    var value = v.AsSpan(s * Hidden + h * HeadSize, HeadSize);
                    for (var i = 0; i < HeadSize; i++) output[i] += weight * value[i];
                }
            });
            Linear(context, n, Hidden, Hidden, p + "attention.output.dense", attended);
            for (var i = 0; i < attended.Length; i++) attended[i] += x[i];
            LayerNorm(attended, n, Hidden, p + "attention.output.LayerNorm");
            Linear(attended, n, Hidden, Intermediate, p + "intermediate.dense", inner);
            for (var i = 0; i < inner.Length; i++) inner[i] = Gelu(inner[i]);
            Linear(inner, n, Intermediate, Hidden, p + "output.dense", x);
            for (var i = 0; i < x.Length; i++) x[i] += attended[i];
            LayerNorm(x, n, Hidden, p + "output.LayerNorm");
        }
        var logits = new float[n * 2];
        Linear(x, n, Hidden, 2, "classifier", logits);
        if (!HasPunctuation) return (logits, null);
        var marks = new float[n * 4];
        Linear(x, n, Hidden, 4, "punctuation_classifier", marks);
        return (logits, marks);
    }

    private void Linear(float[] input, int rows, int inputs, int outputs, string name, float[] output)
    {
        float[] weight = W(name + ".weight"), bias = W(name + ".bias");
        Parallel.For(0, rows, r =>
        {
            var row = input.AsSpan(r * inputs, inputs);
            for (var o = 0; o < outputs; o++) output[r * outputs + o] = Dot(row, weight.AsSpan(o * inputs, inputs)) + bias[o];
        });
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var sum = Vector<float>.Zero;
        var i = 0;
        for (; i <= a.Length - Vector<float>.Count; i += Vector<float>.Count)
            sum += new Vector<float>(a[i..]) * new Vector<float>(b[i..]);
        var total = Vector.Sum(sum);
        for (; i < a.Length; i++) total += a[i] * b[i];
        return total;
    }

    private void LayerNorm(float[] x, int rows, int size, string name)
    {
        float[] gamma = W(name + ".weight"), beta = W(name + ".bias");
        for (var r = 0; r < rows; r++)
        {
            var row = x.AsSpan(r * size, size);
            var mean = 0f;
            foreach (var value in row) mean += value;
            mean /= size;
            var variance = 0f;
            foreach (var value in row) variance += (value - mean) * (value - mean);
            var inverse = 1f / MathF.Sqrt(variance / size + LayerNormEpsilon);
            for (var i = 0; i < size; i++) row[i] = (row[i] - mean) * inverse * gamma[i] + beta[i];
        }
    }

    private static float Gelu(float x) => 0.5f * x * (1f + (float)Erf(x / Math.Sqrt(2)));

    // Numerical Recipes erfc: fractional error below 1.2e-7.
    private static double Erf(double x)
    {
        var z = Math.Abs(x);
        var t = 1 / (1 + 0.5 * z);
        var erfc = t * Math.Exp(-z * z - 1.26551223 + t * (1.00002368 + t * (0.37409196 + t * (0.09678418 + t * (-0.18628806
            + t * (0.27886807 + t * (-1.13520398 + t * (1.48851587 + t * (-0.82215223 + t * 0.17087277)))))))));
        return x >= 0 ? 1 - erfc : erfc - 1;
    }

    // ---- Which proposed deletions are safe ------------------------------------------------------------------------

    private static readonly char[] Strip = ['.', ',', '?', '!', ';', ':'];
    private static readonly HashSet<string> Filler = Words("um uh uhm umm er erm ah hmm mm like you know");
    private static readonly HashSet<string> Cue = Words("no wait sorry actually i mean scratch that or rather oops make never mind let me rephrase start over well");
    private static readonly HashSet<string> StrongCue = Words("no wait sorry actually oops rather");
    private static readonly HashSet<string> CuePhrase = new(["i mean", "scratch that", "or rather", "no wait", "wait no", "never mind", "start over"], StringComparer.Ordinal);
    private static readonly HashSet<string> Function = Words(
        "i we you he she they it the a an to and but so or of in on for with at is was are be that this it's i'm there's if when "
        + "what can could would should will do did have has had my our your just then there not going want think need maybe like um uh");
    private static readonly HashSet<string> Subject = Words("i we he she they it it's i'm we're they're there's that's there i'll we'll i've we've i'd");
    // A dropped opener must stop mid-thought, so what remains was never part of it.
    private static readonly HashSet<string> Midway = Words(
        "to the a an we i it is was that of for and so if when but my our this there's it's i'm we're they he she be with at in on");
    private static readonly HashSet<string> Be = Words("is was be are were it's that's he's she's being been");
    private static readonly HashSet<string> LikeVerb = Words("don't didn't doesn't would i'd we'd you'd they'd really i we they");
    private static readonly HashSet<string> WordNumbers = Words("one two three four five six seven eight nine ten eleven twelve fifteen twenty thirty forty fifty hundred thousand million half a-few");
    private static readonly HashSet<string> Pronoun = Words("i i've i'm i'd i'll we you he she they it we've we're you're");
    private static readonly HashSet<string> Deliberate = Words("very really so no yes yeah ha hey bye please okay ok blah testing go wait sorry thank knock come more again over never la na boo");
    private static readonly HashSet<string> Determiner = Words("a an the her his my your our their this that its");
    private static readonly HashSet<string> Pairing = Words("to by in for after and or");
    private static readonly HashSet<string> Doubled = Words("that had on in out up off is");
    private static readonly HashSet<string> RepairSkip = Words("make it that");

    private static HashSet<string> Words(string words) => new(words.Split(' '), StringComparer.Ordinal);
    private static string Bare(string word) => word.Trim(Strip).ToLowerInvariant();
    private static bool EndsSentence(string word) => word.EndsWith('.') || word.EndsWith('?') || word.EndsWith('!');

    /// <summary>
    /// Deletes the words the model marks, except where a deletion could change meaning, and keeps sentence ends and
    /// capitals tidy. Words containing a dictionary placeholder are never deleted.
    /// </summary>
    public string Apply(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? text : Delete(text, words, DeleteProbabilities(words));
    }

    /// <summary>
    /// Repairs each word's mark where the punctuation head is confident it is wrong, then deletes as <see cref="Apply"/>
    /// does, from the same encoder pass. The last word's mark is left alone.
    /// </summary>
    /// <remarks>
    /// Removing a break lowercases the next word unless it is "I", has a capital past its first letter or is a
    /// placeholder; adding one capitalizes it. A "!" counts as a break, so it stays when a break is predicted.
    /// </remarks>
    internal string RepairAndApply(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return text;
        var (delete, marks) = Predict(words);
        if (marks.Length == 0) return Delete(text, words, delete);
        for (var i = 0; i + 1 < words.Length; i++)
        {
            var current = MarkOf(words[i]);
            var best = 0;
            for (var m = 1; m < 4; m++) if (marks[i * 4 + m] > marks[i * 4 + best]) best = m;
            if ((Mark)best == current || marks[i * 4 + best] < PunctuationThreshold) continue;
            words[i] = WithMark(words[i], (Mark)best);
            bool wasBreak = current >= Mark.Break, isBreak = best >= (int)Mark.Break;
            var next = words[i + 1];
            if (wasBreak && !isBreak && char.IsUpper(next[0]) && next != "I" && !next.StartsWith("I'", StringComparison.Ordinal)
                && !next.StartsWith("I\u2019", StringComparison.Ordinal) && !next.Skip(1).Any(char.IsUpper)
                && !next.Contains(TranscriptFinishing.PlaceholderPrefix, StringComparison.Ordinal))
                words[i + 1] = char.ToLowerInvariant(next[0]) + next[1..];
            else if (isBreak && !wasBreak && char.IsLower(next[0]))
                words[i + 1] = char.ToUpperInvariant(next[0]) + next[1..];
        }
        return Delete(string.Join(' ', words), words, delete);
    }

    private const string Closers = "\"'\u201d\u2019\u00bb)]}";
    private const string Marks = ".,?!;:";

    private static Mark MarkOf(string word)
    {
        var body = word.TrimEnd(Closers.ToCharArray());
        var run = body[body.TrimEnd(Marks.ToCharArray()).Length..];
        return run.Contains('?') ? Mark.Question : run.Contains('.') || run.Contains('!') ? Mark.Break : run.Length > 0 ? Mark.Comma : Mark.None;
    }

    private static string WithMark(string word, Mark mark)
    {
        var body = word.TrimEnd(Closers.ToCharArray());
        var closers = word[body.Length..];
        var bare = body.TrimEnd(Marks.ToCharArray());
        return bare + mark switch { Mark.Comma => ",", Mark.Break => ".", Mark.Question => "?", _ => "" } + closers;
    }

    private static string Delete(string text, string[] words, float[] probabilities)
    {
        var drop = new bool[words.Length];
        for (var i = 0; i < words.Length; i++)
        {
            // The model lowercases, so it reads the acronym "ER" as the filler "er".
            var bare = words[i].Trim(Strip);
            var acronym = bare.Length > 1 && bare.All(char.IsUpper);
            drop[i] = probabilities[i] >= 0.5f && !acronym && !words[i].Contains(TranscriptFinishing.PlaceholderPrefix, StringComparison.Ordinal);
        }
        for (var i = 0; i < words.Length; i++)
        {
            if (!drop[i] || Bare(words[i]) != "like") continue;
            if (words[i].EndsWith(','))
            {
                if (i > 0 && Pronoun.Contains(Bare(words[i - 1]))) drop[i] = false; // "If you like, I can"
                continue;
            }
            var previous = i > 0 ? Bare(words[i - 1]) : "";
            var rawPrevious = i > 0 ? words[i - 1].Trim(Strip) : "";
            var next = i + 1 < words.Length ? Bare(words[i + 1]) : "";
            // "like 30" means about; "is like a maze" compares; "ADEs like T3 Code" gives examples.
            if (next.Any(char.IsDigit) || WordNumbers.Contains(next) || (Be.Contains(previous) && Determiner.Contains(next))
                || LikeVerb.Contains(previous)
                || (rawPrevious.EndsWith('s') && !Function.Contains(previous) && previous.Length > 3 && !rawPrevious.EndsWith("'s", StringComparison.Ordinal)))
                drop[i] = false;
        }
        for (var i = 0; i < words.Length;)
        {
            if (!drop[i]) { i++; continue; }
            var j = i;
            while (j < words.Length && drop[j]) j++;
            var clauseStart = i == 0 || EndsSentence(words[i - 1]) || words[i - 1].EndsWith(',');
            var after = new List<string>();
            for (var k = j; k < words.Length; k++) if (!drop[k]) after.Add(words[k]);
            if (!Safe(words[i..j], after, clauseStart)) Array.Fill(drop, false, i, j - i);
            i = j;
        }
        var kept = new List<string>(words.Length);
        for (var i = 0; i < words.Length; i++)
        {
            var w = words[i];
            if (drop[i])
            {
                // A deleted sentence end still ends the sentence before it.
                if (EndsSentence(w) && kept.Count > 0 && !EndsSentence(kept[^1]) && !kept[^1].EndsWith(',')) kept[^1] += w[^1];
                continue;
            }
            if (kept.Count > 0 && EndsSentence(kept[^1]) && char.IsLower(w[0])) w = char.ToUpperInvariant(w[0]) + w[1..];
            kept.Add(w);
        }
        if (kept.Count == 0) return text;
        if (char.IsUpper(text[0])) kept[0] = char.ToUpperInvariant(kept[0][0]) + kept[0][1..];
        var output = string.Join(' ', kept);
        var last = text.TrimEnd();
        if (last.Length > 0 && EndsSentence(last[^1..]) && !EndsSentence(output)) output = output.TrimEnd(',', ';', ':') + last[^1];
        return output;
    }

    private static string Kind(string word) => word.Any(char.IsDigit) ? "num" : Pronoun.Contains(word.ToLowerInvariant()) ? "word"
        : word.Length > 0 && char.IsUpper(word[0]) ? "name" : "word";

    /// <summary>Deleting content needs evidence of a repair: a cue, a restart, or a repeat of what follows.</summary>
    private static bool Safe(string[] run, List<string> after, bool clauseStart)
    {
        var ws = run.Select(Bare).ToArray();
        if (ws.All(Cue.Contains) && !ws.All(Filler.Contains)) return false; // "I mean it", "never mind"
        if (ws.All(Filler.Contains))
            // "you know" is a filler only when set off by commas; "You know the place?" is a question.
            return !ws.Contains("know") || run[^1].EndsWith(',') || run[0].StartsWith(',');
        var next = after.Take(ws.Length + 3).Select(Bare).ToArray();
        if (StrongCue.Contains(ws[^1]) || (ws.Length > 1 && CuePhrase.Contains(ws[^2] + " " + ws[^1])))
        {
            // The repair must replace every content word the correction removes, or the sentence loses facts.
            var removed = ws.Count(w => !Function.Contains(w) && !Cue.Contains(w));
            var repair = new List<string>();
            foreach (var w in after)
            {
                var bare = Bare(w);
                if (RepairSkip.Contains(bare) && repair.Count == 0) continue;
                repair.Add(bare);
                if (EndsSentence(w) || w.EndsWith(',')) break;
            }
            var supplied = repair.Count(w => !Function.Contains(w) && !Cue.Contains(w));
            if (removed == 0) return true;
            // The repair must start like what it replaces: "at Jen's, no, at Tony's", "Friday, actually Monday".
            var first = run[0].Trim(Strip);
            var lead = after.Select(w => w.Trim(Strip)).FirstOrDefault(w => !RepairSkip.Contains(w.ToLowerInvariant())) ?? "";
            if (ws[0] == "make" || Pronoun.Contains(lead.ToLowerInvariant())) return false;
            if (first.Equals(lead, StringComparison.OrdinalIgnoreCase)) return supplied > 0; // "in the drive, no, in my Dropbox"
            var sameStart = Kind(first) == Kind(lead) && !Function.Contains(first.ToLowerInvariant()) && !Function.Contains(lead.ToLowerInvariant());
            return supplied >= removed && sameStart;
        }
        var content = ws.Count(w => !Function.Contains(w));
        if (ws.Length == 2 && Pairing.Contains(ws[1]) && next.Length > 0 && next[0] == ws[0]) return false; // "head to head"
        if (ws.Length == 1 && Doubled.Contains(ws[0]) && next.Length > 0 && next[0] == ws[0]) return false; // "going on on this"
        if (content > 0 && next.Length >= ws.Length && next.AsSpan(0, ws.Length).SequenceEqual(ws))
        {
            // A stutter inside a sentence goes: "into multiple multiple pages". A repeat set off by commas or ending
            // the sentence is said on purpose: "Testing, testing.", "jigga jigga."
            if (ws.Any(Deliberate.Contains) || EndsSentence(run[^1])) return false;
            return after.Count > ws.Length && !EndsSentence(after[ws.Length - 1]);
        }
        var shared = 0;
        while (shared < Math.Min(ws.Length, next.Length) && ws[shared] == next[shared]) shared++;
        if (next.Length > 0 && shared >= 1 && ws.Length - shared <= 1 && content <= 1) return true; // "I think we, I think that we"
        // An abandoned opener before a new clause: "So we, I want".
        return clauseStart && content == 0 && ws.Length <= 4 && Midway.Contains(ws[^1]) && next.Length > 0 && Subject.Contains(next[0]);
    }
}
