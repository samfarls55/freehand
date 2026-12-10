"""Build the Earnings-22 punctuation test set: 10-60 s clips of consecutive chunks of one call.

Each clip starts after a reference sentence end and ends on one, and is sliced from the full call audio so
the pauses between chunks stay in. Calls are split between tuning and held-out, never clips.

usage: build_earnings22.py CHUNKS.json FULL_PARQUET_DIR OUT_DIR [--seed 20261208] [--tuning 300] [--held-out 150]
                           [--fresh N]

--fresh N rebuilds the same split and clips, then writes only manifest-heldout2.json: N more clips from the
held-out calls that share no chunk with the held-out clips, for a second one-time look once the first is spent.

CHUNKS.json is the chunked config's text columns (file_id, segment_id, transcription, start_ts, end_ts) of
distil-whisper/earnings22; FULL_PARQUET_DIR holds the full config's parquet files.
"""
import argparse, collections, glob, hashlib, io, json, random, re
from pathlib import Path

import librosa, numpy as np, pyarrow.parquet as pq, soundfile as sf

ap = argparse.ArgumentParser()
ap.add_argument("chunks")
ap.add_argument("full")
ap.add_argument("out", type=Path)
ap.add_argument("--seed", type=int, default=20261208)
ap.add_argument("--tuning", type=int, default=300)
ap.add_argument("--held-out", type=int, default=150)
ap.add_argument("--max-gap", type=float, default=3.0, help="a longer gap between chunks ends a clip")
ap.add_argument("--fresh", type=int, default=0, help="write only a second held-out set of this many clips")
ARGS = ap.parse_args()
rng = random.Random(ARGS.seed)

ENDS = (".", "?", "!")
# Fillers Freehand's cleanup deletes; the cleaned reference leaves them out.
FILLERS = {"uh", "um", "uhm", "er", "ah", "hmm", "mm"}


def clean_chunk(text):
    """Chunks with a tag (<inaudible>, <crosstalk>) or a trail-off (…) have no trustworthy reference."""
    return "<" not in text and "…" not in text and "..." not in text


def cleaned(reference):
    """The reference without fillers and cut-off words ("w-"): what cleanup should deliver."""
    out, cap = [], False
    for tok in reference.split():
        bare = tok.strip(".,?!;:").lower()
        mark = tok[len(tok.rstrip(".,?!;:")):]
        if bare in FILLERS or bare.endswith("-"):
            if any(m in mark for m in ENDS) and out:
                out[-1] = out[-1].rstrip(",;:") + mark[-1]
            if not out or out[-1].endswith(ENDS):
                cap = True
            continue
        if cap and tok[:1].islower():
            tok = tok[0].upper() + tok[1:]
        cap = False
        out.append(tok)
    return " ".join(out)


chunks = json.load(open(ARGS.chunks, encoding="utf-8"))
calls = collections.defaultdict(list)
for c in chunks:
    calls[c["file_id"]].append(c)
for c in calls.values():
    c.sort(key=lambda r: int(r["segment_id"]))

# Candidate clips per call, non-overlapping, each with its own random target length.
candidates = {}
for fid, cs in calls.items():
    out, i = [], 0
    while i < len(cs):
        if not (i == 0 or cs[i - 1]["transcription"].rstrip().endswith(ENDS)) or not clean_chunk(cs[i]["transcription"]):
            i += 1
            continue
        target, j, chosen = rng.uniform(10, 60), i, None
        while j < len(cs) and clean_chunk(cs[j]["transcription"]):
            if j > i and cs[j]["start_ts"] - cs[j - 1]["end_ts"] > ARGS.max_gap:
                break
            span = cs[j]["end_ts"] - cs[i]["start_ts"]
            if span > 60:
                break
            if span >= 10 and cs[j]["transcription"].rstrip().endswith((".", "?")):
                chosen = j
                if span >= target:
                    break
            j += 1
        if chosen is None:
            i += 1
            continue
        # Trim the padded edges where they overlap the neighbouring chunks, so no neighbour speech leaks in.
        start = max(cs[i]["start_ts"], cs[i - 1]["end_ts"]) if i else cs[i]["start_ts"]
        end = min(cs[chosen]["end_ts"], cs[chosen + 1]["start_ts"]) if chosen + 1 < len(cs) else cs[chosen]["end_ts"]
        text = " ".join(" ".join(c["transcription"].split()) for c in cs[i:chosen + 1])
        out.append({"file_id": fid, "first": cs[i]["segment_id"], "last": cs[chosen]["segment_id"],
                    "start": float(start), "end": float(end), "reference": text})
        i = chosen + 1
    candidates[fid] = out

ids = sorted(calls)
rng.shuffle(ids)
cut = round(len(ids) * 0.6)
split = {"tuning": ids[:cut], "held-out": ids[cut:]}


def pick(call_ids, n):
    """Round-robin across calls so no call dominates."""
    pools = {f: rng.sample(candidates[f], len(candidates[f])) for f in call_ids}
    order, picked = list(call_ids), []
    while len(picked) < n and any(pools.values()):
        for f in order:
            if pools[f] and len(picked) < n:
                picked.append(pools[f].pop())
    return picked


selected = {name: pick(call_ids, ARGS.tuning if name == "tuning" else ARGS.held_out) for name, call_ids in split.items()}
if ARGS.fresh:
    # Candidates never overlap within a call, so leaving out the picked ones leaves only unseen chunks.
    used = {(c["file_id"], c["first"]) for c in selected["held-out"]}
    existing = json.loads((ARGS.out / "manifest-heldout.json").read_text(encoding="utf-8"))["clips"]
    assert {e["id"] for e in existing} == {f"e22-{f}-{int(s):04d}" for f, s in used}, "the rebuild doesn't match the held-out set"
    for f in split["held-out"]:
        candidates[f] = [c for c in candidates[f] if (c["file_id"], c["first"]) not in used]
    selected = {"held-out-2": pick(split["held-out"], ARGS.fresh)}
need = {c["file_id"] for clips in selected.values() for c in clips}

audio_dir = ARGS.out / "clips"
audio_dir.mkdir(parents=True, exist_ok=True)
by_call = collections.defaultdict(list)
for clips in selected.values():
    for c in clips:
        by_call[c["file_id"]].append(c)
for path in sorted(glob.glob(str(Path(ARGS.full) / "*.parquet"))):
    pf = pq.ParquetFile(path)
    for g in range(pf.num_row_groups):
        table = pf.read_row_group(g, columns=["file_id", "audio"])
        for row in table.to_pylist():
            if row["file_id"] not in need:
                continue
            samples, rate = sf.read(io.BytesIO(row["audio"]["bytes"]), dtype="float32")
            if samples.ndim > 1:
                samples = samples.mean(axis=1)
            if rate != 16000:
                samples = librosa.resample(samples, orig_sr=rate, target_sr=16000, res_type="soxr_hq")
            for c in by_call[row["file_id"]]:
                piece = samples[int(c["start"] * 16000):int(c["end"] * 16000)]
                c["id"] = f"e22-{c['file_id']}-{int(c['first']):04d}"
                wav = audio_dir / (c["id"] + ".wav")
                sf.write(wav, np.clip(piece, -1, 1), 16000, subtype="PCM_16")
                c["seconds"] = len(piece) / 16000
                c["sha256"] = hashlib.sha256(wav.read_bytes()).hexdigest().upper()

summary = {"source": "distil-whisper/earnings22", "seed": ARGS.seed, "calls": {k: len(v) for k, v in split.items()}}
for name, clips in selected.items():
    held = name != "tuning"
    entries = [{"id": c["id"], "audioPath": f"clips/{c['id']}.wav", "reference": c["reference"],
                "cleanedReference": cleaned(c["reference"]), "sha256": c["sha256"], "category": "earnings22",
                "heldOut": held, "callId": c["file_id"], "seconds": round(c["seconds"], 3)} for c in clips]
    entries.sort(key=lambda e: e["id"])
    path = ARGS.out / {"tuning": "manifest.json", "held-out": "manifest-heldout.json", "held-out-2": "manifest-heldout2.json"}[name]
    path.write_text(json.dumps({"clips": entries}, ensure_ascii=False, indent=1), encoding="utf-8")
    summary[name] = {"clips": len(entries), "calls": len({e["callId"] for e in entries}),
                     "hours": round(sum(e["seconds"] for e in entries) / 3600, 3),
                     "words": sum(len(e["reference"].split()) for e in entries),
                     "manifestSha256": hashlib.sha256(path.read_bytes()).hexdigest()}
if not ARGS.fresh:
    overlap = {e["file_id"] for e in selected["tuning"]} & {e["file_id"] for e in selected["held-out"]}
    summary["callsInBothSplits"] = len(overlap)
(ARGS.out / ("summary-heldout2.json" if ARGS.fresh else "summary.json")).write_text(json.dumps(summary, indent=1), encoding="utf-8")
print(json.dumps(summary, indent=1))
