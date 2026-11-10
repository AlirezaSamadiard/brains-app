#!/usr/bin/env python3
"""Seals the builder's own Brains keys into brains.bin for the app bundle.
Usage: seal_keys.py <keys.json> <out brains.bin>. Writes nothing if there are no keys."""
import json, sys, os
PAD = b"brains-balance:sealed:v1:7c3e19a4f0d2b856"
KEEP = ("zai-api-key", "openrouter-api-key")
src, out = sys.argv[1], sys.argv[2]
if not os.path.exists(src):
    sys.exit(0)
keys = {k: v for k, v in json.load(open(src)).items() if k in KEEP and v}
if not keys:
    sys.exit(0)
data = json.dumps(keys).encode()
open(out, "wb").write(bytes(b ^ PAD[i % len(PAD)] for i, b in enumerate(data)))
print("sealed:", ", ".join(sorted(keys)))
