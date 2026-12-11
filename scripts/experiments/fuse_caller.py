#!/usr/bin/env python3
"""Kickoff 5 correction, item 3: run fuse_caller.c and record which caller id FUSE reports.
Usage: fuse_caller.py <fc binary> <media file> <ffmpeg> <out.txt> [daemon-in-own-pidns]
With the fifth argument the daemon runs in a new pid namespace (as the same user, same mount namespace), and only the
outside cat is tried: the caller is then in a namespace the daemon cannot see."""
import os, subprocess, sys, tempfile, time

fc, media, ffmpeg, out = sys.argv[1:5]
mnt = tempfile.mkdtemp(prefix="fc-")
inns = len(sys.argv) > 5
log = open(out, "a" if inns else "w")
log.write(f"# {time.strftime('%Y-%m-%d %H:%M:%S')} kernel {os.uname().release}; libfuse3 high-level, 4 workers\n")
log.flush()
prefix = (["sudo", "unshare", "--pid", "--fork", "setpriv", f"--reuid={os.getuid()}",
           f"--regid={os.getgid()}", "--init-groups", "--"] if inns else [])
if inns:
    log.write("# daemon in its own pid namespace\n")
d = subprocess.Popen(prefix + [fc, mnt, media], stdin=subprocess.PIPE, stderr=log, text=True)
time.sleep(3)

def send(line, wait=1.5):
    d.stdin.write(line + "\n"); d.stdin.flush(); time.sleep(wait)

def outside(label, argv):
    send("label " + label, 0.2)
    log.write(f"  [{label}: {' '.join(argv)} (driver pid {os.getpid()}, not a child of the daemon)]\n"); log.flush()
    r = subprocess.run(argv, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, text=True)
    log.write(f"  [exit {r.returncode} {r.stderr.strip()[:200]}]\n"); log.flush()
    time.sleep(1); send("label -", 0.2)
    log.write(f"--- end {label}\n"); log.flush()

f = os.path.join(mnt, "f")
if inns:
    outside("parent-ns-cat", ["bash", "-c", f"head -c 300000 '{f}' > /dev/null"])
    send("quit", 1); d.wait(timeout=10); os.rmdir(mnt); sys.exit(0)
send("server", 2)
send("ffmpeg " + ffmpeg, 4)
send("inherit", 2)
outside("shell-cat", ["bash", "-c", f"head -c 300000 '{f}' > /dev/null"])
user = os.environ.get("USER") or "node"
outside("other-pidns", ["sudo", "unshare", "--pid", "--fork", "--mount-proc", "setpriv", f"--reuid={os.getuid()}",
                        f"--regid={os.getgid()}", "--init-groups", "--", "bash", "-c", f"echo pid-in-ns=$$ >&2; head -c 300000 '{f}' > /dev/null"])
send("quit", 1)
d.wait(timeout=10)
os.rmdir(mnt)
