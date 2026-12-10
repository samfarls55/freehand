# Cleanup tagger training

These scripts train and export the ELECTRA-small tagger that transcript cleanup runs
(`src/Freehand.Core/CleanupTagger.cs`). See [transcript cleanup](../../docs/TRANSCRIPT-CLEANUP.md)
for what the model does in the app.

| Script | Does |
|---|---|
| `gen.py` | Makes keep/delete training examples by injecting disfluencies into fluent text |
| `train_tagger.py` | Fine-tunes ELECTRA-small on those examples |
| `tag_eval.py` | Runs model plus the Python rules over cleanup case sets |
| `score_cleanup.py` | Scores `tag_eval.py` output against the case sets |
| `cleanup_rules.py` | Python copy of the fixed rules in `DictationCleanup.cs`, used by `tag_eval.py` |
| `export_weights.py` | Writes `cleanup-tagger.bin` and the C# parity vectors |

Training data is not in the repository. Put it in one folder and pass it as `--data`.

| File | Source | License | Download |
|---|---|---|---|
| `tm2-*.json` | Taskmaster-2 (2020), user turns | CC BY 4.0 | `github.com/google-research-datasets/Taskmaster`, folder `TM-2-2020/data` |
| `disflqa-{train,dev,test}.json` | Disfl-QA | CC BY 4.0 | `github.com/google-research-datasets/disfl-qa` |
| `dictation-fluent.jsonl` | Dictation-style sentences written for this project, one `{"text"}` per line | Generated | Not published; any fluent JSONL text works |
| Markdown prose (`--docs`) | Local `docs/` and `README.md` files | Your own | Local |

The base model is `google/electra-small-discriminator` (Apache 2.0), fetched by `transformers`.

## Run

The scripts run in WSL with Python 3.12, PyTorch and `transformers` on a CUDA GPU.

```sh
python gen.py train.jsonl 240000 --data DATA --seed 5 --docs '/mnt/c/dev/*/docs/**/*.md'
python gen.py val.jsonl 4000 --data DATA --seed 6
python train_tagger.py train.jsonl val.jsonl MODEL --epochs 2
python tag_eval.py MODEL 0.5 CASES.json:OUT.json
python score_cleanup.py CASES.json OUT.json
python export_weights.py MODEL ../../src/Freehand.Core/Resources/cleanup-tagger.bin \
  ../../tests/Freehand.Core.Tests/cleanup-tagger-vectors.json --texts DATA/dictation-fluent.jsonl
```

`tag_eval.py` imports `cleanup_rules.py` from this folder, so run it from here or put this
folder on `PYTHONPATH`.

The shipped `cleanup-tagger.bin` (SHA-256 `3cf67f1a…01de`) is the export of a checkpoint
trained on data from an earlier version of `gen.py`. `gen.py` here is the newest generator.
