"""Measure native CRC payload throughput; this is not a closed-loop latency test."""
import argparse
import ctypes
import json
import hashlib
from pathlib import Path
import statistics
import time

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("library", type=Path)
parser.add_argument("--payload-bytes", type=int, default=65536)
parser.add_argument("--iterations", type=int, default=1000)
parser.add_argument("--repeats", type=int, default=3)
args = parser.parse_args()
if min(args.payload_bytes, args.iterations, args.repeats) <= 0:
    parser.error("payload size, iteration count and repeats must be positive")
library = ctypes.CDLL(str(args.library.resolve()))
crc = library.oec_crc16
crc.argtypes = [ctypes.c_void_p, ctypes.c_size_t]
crc.restype = ctypes.c_uint16
payload = ctypes.create_string_buffer((bytes(range(256)) * ((args.payload_bytes + 255) // 256))[:args.payload_bytes])
checksum = crc(payload, args.payload_bytes)
rates = []
for _ in range(args.repeats):
    start = time.perf_counter()
    for _ in range(args.iterations):
        crc(payload, args.payload_bytes)
    rates.append(args.payload_bytes * args.iterations / (time.perf_counter() - start) / 1e6)
print(json.dumps({"library": str(args.library.resolve()), "library_sha256": hashlib.sha256(args.library.read_bytes()).hexdigest(), "payload_bytes": args.payload_bytes,
                  "iterations": args.iterations, "crc16": checksum,
                  "median_mb_per_second": statistics.median(rates), "runs_mb_per_second": rates}, indent=2))
