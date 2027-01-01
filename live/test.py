"""Paketlenen sunucuyu gerçekten başlatır. Live'a bağlanmaz: olmayan bir kapı verilir."""
import json
import math
import os
import struct
import subprocess
import sys
import tempfile

START = "from ableton_live_mcp.server import main; main()"


def wav(path, tag, bits, rate=44100, channels=2, seconds=4):
    x = [0.5 * math.sin(2 * math.pi * (440 + 220 * (i % channels)) * (i // channels) / rate) for i in range(rate * seconds * channels)]
    if tag == 3:
        data = struct.pack("<%df" % len(x), *x)
    elif bits == 16:
        data = struct.pack("<%dh" % len(x), *[int(v * 32767) for v in x])
    else:
        data = b"".join(int(v * 8388607).to_bytes(3, "little", signed=True) for v in x)
    align = channels * bits // 8
    head = struct.pack("<HHIIHH", tag, channels, rate, rate * align, align, bits)
    with open(path, "wb") as f:
        f.write(b"RIFF" + struct.pack("<I", 36 + len(data)) + b"WAVEfmt " + struct.pack("<I", 16) + head + b"data" + struct.pack("<I", len(data)) + data)


def main():
    before = {os.path.join(r, f) for r, _, fs in os.walk(os.path.dirname(sys.executable)) for f in fs}
    p = subprocess.Popen([sys.executable, "-B", "-c", START], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                         env=dict(os.environ, ABLETON_PORT="1"))

    def ask(i, method, params):
        p.stdin.write((json.dumps({"jsonrpc": "2.0", "id": i, "method": method, "params": params}) + "\n").encode())
        p.stdin.flush()
        for line in p.stdout:
            m = json.loads(line)
            if m.get("id") == i:
                return m["result"]
        raise SystemExit("sunucu kapandı")

    try:
        info = ask(1, "initialize", {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "test", "version": "1"}})["serverInfo"]
        assert info["version"] == "2.0.1", info
        p.stdin.write(b'{"jsonrpc":"2.0","method":"notifications/initialized"}\n')
        tools = ask(2, "tools/list", {})["tools"]
        assert len(tools) == 73, len(tools)
        with tempfile.TemporaryDirectory() as d:
            for n, (tag, bits) in enumerate([(1, 16), (1, 24), (3, 32)]):
                path = os.path.join(d, "ş%d.wav" % bits)
                wav(path, tag, bits)
                r = ask(10 + n, "tools/call", {"name": "analyze_audio_file", "arguments": {"path": path}})
                assert not r.get("isError"), r
                got = json.loads(r["content"][0]["text"])
                assert abs(got["analyzed_seconds"] - 4) < 1e-6 and abs(got["channels"][0]["rms_dbfs"] + 9.03) < 0.02, got
    finally:
        p.stdin.close()
        try:
            p.wait(5)
        except subprocess.TimeoutExpired:
            p.kill()
    after = {os.path.join(r, f) for r, _, fs in os.walk(os.path.dirname(sys.executable)) for f in fs}
    assert after == before, sorted(after - before)[:5]
    print("Live sunucusu: %d arac, WAV olcumu dogru" % len(tools))


main()
