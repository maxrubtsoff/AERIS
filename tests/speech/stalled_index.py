"""Stand-in for an invalid numerical reply or a stalled subprocess."""
import struct
import sys
import time

sys.stdout.buffer.write(b"ready\n")
sys.stdout.buffer.flush()
line = sys.stdin.buffer.readline()
value = float('nan') if line.strip() == b'"invalid"' else 1
sys.stdout.buffer.write(struct.pack("<f", value) + bytes(383 * 4))
sys.stdout.buffer.flush()
time.sleep(30)
