#!/usr/bin/env python3
"""Time equal batches of simulation ticks on a local planet client. Leave it paused."""
import argparse
import csv
import json
from pathlib import Path
import socket
import sys
import time


def positive(text):
    n = int(text)
    if n < 1:
        raise argparse.ArgumentTypeError("expected a positive integer")
    return n


def measure(args, channel, replies):
    def command(text):
        channel.sendall(f"1 {text}\n".encode())
        for line in replies:
            reply = json.loads(line)
            if str(reply.get("id")) == "1":
                if not reply["ok"]:
                    raise RuntimeError(reply["error"])
                return reply["data"]
        raise EOFError("client disconnected")

    state = command("state")
    if not state.get("player"):
        raise RuntimeError("load a planet save before measuring")
    if not state["paused"]:
        command("pause")
    if args.actor:
        command("select " + args.actor)
    warmup = 6 if args.start_tick is None else args.start_tick - command("state")["tick"]
    if warmup < 1:
        raise ValueError("choose a start tick later than the paused tick")
    command(f"step {warmup}")
    time.sleep(args.settle)

    out = csv.writer(sys.stdout)
    out.writerow(["batch", "tick", "ticks", "seconds", "ms_per_tick", "animals", "squad"])
    for batch in range(args.batches):
        start = time.perf_counter()
        step = command(f"step {args.ticks}")
        elapsed = time.perf_counter() - start
        count = step["ticksRun"]
        if count != args.ticks:
            raise RuntimeError(f"expected {args.ticks} ticks, ran {count}")
        view = command("observe --full --radius 10000")
        if args.snapshots:
            path = args.snapshots / f"{batch}.json"
            path.write_text(json.dumps(view), encoding="utf-8")
        out.writerow([batch, step["tick"], count, round(elapsed, 5), round(1000 * elapsed / count, 3),
                      view["nearby"]["animalsCount"], len(view["squad"])])
        sys.stdout.flush()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("port", type=positive)
    parser.add_argument("--actor", help="select this character before settling, e.g. c:1.0")
    parser.add_argument("--start-tick", type=positive, help="advance to this tick instead of stepping six ticks")
    parser.add_argument("--settle", type=positive, default=10, help="seconds to allow tile streaming")
    parser.add_argument("--ticks", type=positive, default=300)
    parser.add_argument("--batches", type=positive, default=8)
    parser.add_argument("--snapshots", type=Path, help="new directory for observations after each batch")
    args = parser.parse_args()
    if args.snapshots:
        args.snapshots.mkdir(parents=True)
    with socket.create_connection(("127.0.0.1", args.port), 600) as channel, channel.makefile(encoding="utf-8") as replies:
        measure(args, channel, replies)


if __name__ == "__main__":
    main()
