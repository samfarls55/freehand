"""Write about 20 hours of VoxPopuli English training segments as a test-set folder, for decoding into
real (speech-model punctuation, reference punctuation) training pairs.

usage: build_voxpopuli.py OUT_DIR SHARD.parquet... [--hours 20] [--seed 20261208]
"""
import argparse, hashlib, io, json, random, re
from pathlib import Path

import numpy as np, pyarrow.parquet as pq, soundfile as sf

ap = argparse.ArgumentParser()
ap.add_argument("out", type=Path)
ap.add_argument("shards", nargs="+")
ap.add_argument("--hours", type=float, default=20)
ap.add_argument("--seed", type=int, default=20261208)
ARGS = ap.parse_args()

rows = []
for shard in ARGS.shards:
    pf = pq.ParquetFile(shard)
    for g in range(pf.num_row_groups):
        t = pf.read_row_group(g, columns=["audio_id", "raw_text", "is_gold_transcript", "speaker_id"])
        rows += [(shard, g, i, r) for i, r in enumerate(t.to_pylist())]
# Gold transcripts with sentence punctuation and capitals.
rows = [x for x in rows if x[3]["is_gold_transcript"] and re.search(r"[.?!,]", x[3]["raw_text"] or "")
        and any(c.isupper() for c in x[3]["raw_text"])]
random.Random(ARGS.seed).shuffle(rows)

# About 20 hours by the transcript's length (roughly 2.6 words a second), then each row group is read once.
budget, chosen = ARGS.hours * 3600 * 2.6, []
for x in rows:
    if budget <= 0:
        break
    chosen.append(x)
    budget -= len(x[3]["raw_text"].split())
clips_dir = ARGS.out / "clips"
clips_dir.mkdir(parents=True, exist_ok=True)
entries, seconds = [], 0.0
groups = {}
for shard, g, i, r in chosen:
    groups.setdefault((shard, g), []).append((i, r))
for (shard, g), members in sorted(groups.items()):
    audio = pq.ParquetFile(shard).read_row_group(g, columns=["audio"]).column(0).to_pylist()
    for i, r in members:
        samples, rate = sf.read(io.BytesIO(audio[i]["bytes"]), dtype="float32")
        if samples.ndim > 1:
            samples = samples.mean(axis=1)
        assert rate == 16000, rate
        if len(samples) < 3 * 16000:
            continue
        cid = "vp-" + re.sub(r"[^\w-]", "-", r["audio_id"])
        wav = clips_dir / (cid + ".wav")
        sf.write(wav, np.clip(samples, -1, 1), 16000, subtype="PCM_16")
        seconds += len(samples) / 16000
        entries.append({"id": cid, "audioPath": f"clips/{cid}.wav", "reference": " ".join(r["raw_text"].split()),
                        "sha256": hashlib.sha256(wav.read_bytes()).hexdigest().upper(), "category": "voxpopuli",
                        "heldOut": False, "speakerId": r["speaker_id"], "seconds": round(len(samples) / 16000, 3)})
entries.sort(key=lambda e: e["id"])
path = ARGS.out / "manifest.json"
path.write_text(json.dumps({"clips": entries}, ensure_ascii=False, indent=1), encoding="utf-8")
summary = {"source": "facebook/voxpopuli en train", "clips": len(entries), "hours": round(seconds / 3600, 3),
           "speakers": len({e["speakerId"] for e in entries}), "manifestSha256": hashlib.sha256(path.read_bytes()).hexdigest()}
(ARGS.out / "summary.json").write_text(json.dumps(summary, indent=1), encoding="utf-8")
print(json.dumps(summary, indent=1))
