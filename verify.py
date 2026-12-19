# SPDX-License-Identifier: GPL-2.0-only
# Adapted from zheznanohana/nekodrop v3.5.0 scripts/test-airdrop-loopback.py.
import json, os, queue, subprocess, tempfile, time, threading
from pathlib import Path

root = Path(__file__).resolve().parent
work = Path(tempfile.mkdtemp(prefix="quietdrop-", dir=root.parent))
print(work, flush=True)
(root / "last-test.txt").write_text(str(work),encoding="utf-8")
engine = Path(os.environ["ProgramFiles"]) / "nekodrop" / "nekodrop-engine.exe"
inbox = work / "inbox"
log = work / "receiver.log"
events = queue.Queue()
def wait_for(predicate, description):
    end = time.monotonic() + 22
    while time.monotonic() < end:
        if receiver.poll() is not None:
            raise RuntimeError(f"Receiver exit {receiver.returncode}")
        if predicate():
            return
        time.sleep(.1)
    raise TimeoutError(description)
def send(**cmd):
    sender.stdin.write((json.dumps(cmd,ensure_ascii=False)+"\n").encode())
    sender.stdin.flush()
def read_events():
    for line in sender.stdout:
        events.put(json.loads(line))
def wait_event(name, states=None):
    end = time.monotonic()+25
    while time.monotonic()<end:
        obj=events.get(timeout=20)
        if obj["event"] in ["fatal","error"] or obj.get("state")=="failed":
            raise RuntimeError(obj)
        if obj["event"]==name and (not states or obj.get("state") in states):
            return obj
    raise TimeoutError(name)

receiver = subprocess.Popen([root / "LoopTest.exe"],cwd=work)
sender = None
try:
    wait_for(lambda: log.exists() and "Receiving True port 28776" in log.read_text(encoding="utf-8"),"receiver ready")
    sender = subprocess.Popen([engine,"airdrop","--loopback","--name","iPhone","--port","28777",
        "--peer","[::1]:28776","--outdir",work,"--keys",work/"keys-s"],cwd=work,
        stdin=subprocess.PIPE,stdout=subprocess.PIPE,creationflags=subprocess.CREATE_NO_WINDOW)
    threading.Thread(target=read_events,daemon=True).start()
    wait_event("ready")
    send(do="look",on=True)
    peer=wait_event("peer")["id"]
    sample=work/"Фото 1234.jpg"
    sample.write_bytes(os.urandom(2451200))
    send(do="send",id="one",peer=peer,files=[str(sample)])
    assert wait_event("send",["declined","sent"])["state"]=="declined"
    assert not list(inbox.iterdir())
    print("Declined, no output",flush=True)
    (work/"allow-test").touch()
    for i in [2,3]:
        send(do="send",id=str(i),peer=peer,files=[str(sample)])
        assert wait_event("send",["declined","sent"])["state"]=="sent"
        assert len(list(inbox.iterdir()))==i-1
        assert all(f.read_bytes()==sample.read_bytes() for f in inbox.iterdir())
        print("Accepted, byte-for-byte match, file count", i-1, flush=True)
    (work/"Проект.txt").write_text("AirDrop demo",encoding="utf-8")
    (work/"Фото.png").write_bytes((work/"notification.png").read_bytes())
    (work/"go").touch()
    for accept in [True,False]:
        e=wait_event("asked")
        print("Offer",e["files"],flush=True)
        assert e["waits"]
        send(do="answer",id=e["id"],accept=accept)
        if accept:
            got=wait_event("stored")
            assert len(got["names"])==2
            for name in got["names"]:
                original="Фото.png" if name.endswith(".png") else "Проект.txt"
                assert (work/name).read_bytes()==(work/original).read_bytes()
            print("Two outbound files match",flush=True)
    assert receiver.wait(8)==0
    report=log.read_text(encoding="utf-8")
    assert "OUTBOUND Отправлено." in report and "DECLINE Получатель отклонил передачу." in report
    print("PASS",flush=True)
finally:
    if sender:
        try:
            send(do="quit")
            sender.wait(5)
        except Exception:
            sender.kill()
    if log.exists(): print(log.read_text(encoding="utf-8"))
    if receiver.poll() is None: receiver.terminate()
    receiver.wait(5)

