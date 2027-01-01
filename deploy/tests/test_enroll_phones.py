"""Runs deploy/enroll-phones.cmd against pretend phones and a small pretend server.

  python deploy/tests/test_enroll_phones.py            (Windows: starts the .cmd file, as a double-click does)
  python deploy/tests/test_enroll_phones.py <pwsh>     (elsewhere: runs the PowerShell part only)
"""
import concurrent.futures, datetime, hashlib, http.server, json, os, pathlib, subprocess, sys, tempfile, threading

HERE = pathlib.Path(__file__).resolve().parent
SOURCE = (HERE.parent / "enroll-phones.cmd").read_text("ascii")
WINDOWS = os.name == "nt"
APK = b"pretend phone app" * 1000
PKG = "com.webapp.mdmagent"
lock = threading.Lock()


class Server(http.server.BaseHTTPRequestHandler):
    def log_message(self, *a): pass

    def answer(self, status, body, kind="application/json"):
        body = body if isinstance(body, bytes) else json.dumps(body).encode()
        self.send_response(status); self.send_header("Content-Type", kind); self.send_header("Content-Length", str(len(body))); self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        self.answer(*((200, APK, "application/octet-stream") if self.path == "/agent/agent.apk" else (404, {})))

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        with lock:
            if self.path == "/api/agent/enroll":
                code = self.server.codes[body["enrollmentToken"]]
                code["left"] -= 1
                self.server.phones[body["device"]["serial"]] = datetime.datetime.now(datetime.timezone.utc).isoformat()
                return self.answer(200, {})
            code = self.server.codes.get(self.headers.get("Authorization", "")[7:])
            if not code: return self.answer(403, {"error": "invalid"})
            at = self.server.phones.get(body["serial"])
            self.answer(200, {"usable": code["left"] > 0, "left": code["left"], "managed": at is not None, "enrolledAt": at, "agentSha256": hashlib.sha256(APK).hexdigest()})


def run(name, phones, expect, left=5, keys="\n\n\n\n", known=(), code=True, check=None, refuse=(), real_adb=False):
    srv = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Server)
    srv.codes = {"Code-_123": {"left": left}} if code else {}
    srv.phones = {s: "2026-12-01T10:00:00Z" for s in known}
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    # A folder with a space, an ampersand and an apostrophe: names that often break batch files.
    with tempfile.TemporaryDirectory(prefix="R & D's pc ", ignore_cleanup_errors=True) as folder, tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as plain:
        folder = pathlib.Path(folder); state = folder / "state.json"
        state.write_text(json.dumps({"phones": phones, "log": []}))
        text = SOURCE.replace("__SERVER__", f"http://127.0.0.1:{srv.server_port}").replace("__CODE__", "Code-_123")
        tool = folder / "Enroll phones.cmd"; tool.write_bytes(text.replace("\n", "\r\n").encode("ascii"))
        adb = pathlib.Path(plain) / ("adb.cmd" if WINDOWS else "adb")
        adb.write_text(f'@"{sys.executable}" "{HERE / "fake_adb.py"}" %*\n' if WINDOWS else f'#!/bin/sh\nexec "{sys.executable}" "{HERE / "fake_adb.py"}" "$@"\n')
        adb.chmod(0o755)
        home = folder / "home"; home.mkdir()
        env = {**os.environ, "FAKE_ADB_STATE": str(state), "PRIME_SHIELD_ADB": str(adb), "PRIME_SHIELD_WAIT": "9", "PRIME_SHIELD_ONCE": "1", "LOCALAPPDATA": str(home)}
        if real_adb: del env["PRIME_SHIELD_ADB"]
        if WINDOWS: command = f'cmd /d /s /c ""{tool}""'  # what Windows runs on a double-click
        else:
            part = folder / "part.ps1"; part.write_text(text[text.rindex("#PS-BEGIN#"):])
            command = [sys.argv[1], "-NoProfile", "-File", str(part)]
        try:
            # Output goes to a file: the background part of the real adb would keep a pipe open for ever.
            with open(pathlib.Path(plain) / "out.txt", "w+") as log:
                p = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=log, stderr=log, text=True, env=env, cwd=folder)
                p.stdin.write(keys); p.stdin.close()
                status = p.wait(90)
        except subprocess.TimeoutExpired:
            status = "TIMED OUT"
            subprocess.run(["taskkill", "/f", "/t", "/pid", str(p.pid)] if WINDOWS else ["kill", str(p.pid)], stdout=subprocess.DEVNULL)
        out = (pathlib.Path(plain) / "out.txt").read_text(errors="replace")
        if real_adb: subprocess.run([str(home / "PrimeShield/platform-tools/adb.exe"), "kill-server"], timeout=30)
        after = json.loads(state.read_text())
    srv.shutdown()
    problems = (["timed out"] if status == "TIMED OUT" else []) + [f"missing: {x}" for x in expect if x not in out] + [f"should not be there: {x}" for x in refuse if x in out]
    for serial, phone in after["phones"].items():
        if any(v != "1" for v in phone.get("flags", {}).values()): problems.append(f"{serial} left as not set up: {phone['flags']}")
    if check and not check(after): problems.append("wrong end state: " + json.dumps(after["phones"]))
    return name, problems, out, status


ready = lambda **k: {"state": "device", **k}
installs = lambda s: sum("install" in a for a in s["log"])
TESTS = [
    dict(name="one phone", phones={"A1": ready()}, expect=["This PC is ready", "moto g45 5G  (A1)", "is enrolled and is now in the console"], check=lambda s: s["phones"]["A1"].get("enrolled") and s["phones"]["A1"]["owner"] == PKG),
    dict(name="three phones on a hub", phones={"A1": ready(), "A2": ready(), "A3": ready()}, expect=["Done so far: 3"], check=lambda s: all(p.get("enrolled") for p in s["phones"].values())),
    dict(name="skip a phone", phones={"A1": ready()}, keys="s\n\n", expect=["Skipped"], check=lambda s: installs(s) == 0 and "owner" not in s["phones"]["A1"]),
    dict(name="account on the phone", phones={"A1": ready(accounts=1)}, expect=["[NOT DONE] There is still an account"], check=lambda s: installs(s) == 0),
    dict(name="managed by another app", phones={"A1": ready(owner="com.other.mdm")}, expect=["already managed by another app (com.other.mdm)"], check=lambda s: installs(s) == 0),
    dict(name="already enrolled", phones={"A1": ready(owner=PKG, enrolled=True)}, known=["A1"], expect=["already enrolled. Nothing to do"], check=lambda s: installs(s) == 0),
    dict(name="erased phone comes back", phones={"A1": ready()}, known=["A1"], expect=["is enrolled and is now in the console"], check=lambda s: s["phones"]["A1"].get("enrolled")),
    dict(name="other serial number on the cable", phones={"usb-1": ready(serial="ZY22ABC")}, expect=["is enrolled and is now in the console"]),
    dict(name="erased phone without internet", phones={"A1": ready(offline=True)}, known=["A1"], expect=["has not reached the console yet"], refuse=["is now in the console"]),
    dict(name="stopped halfway before", phones={"A1": ready(owner=PKG)}, expect=["is enrolled and is now in the console"], check=lambda s: installs(s) == 0),
    dict(name="phone refuses the app", phones={"A1": ready(install="restricted")}, expect=["Install via USB"], check=lambda s: "owner" not in s["phones"]["A1"]),
    dict(name="last phone of the code", phones={"A1": ready()}, left=1, expect=["is enrolled and is now in the console", "Phones enrolled now: 1"]),
    dict(name="code used up", phones={"A1": ready()}, left=0, expect=["[STOPPED]", "phone limit"], check=lambda s: s["log"] == []),
    dict(name="code revoked", phones={"A1": ready()}, code=False, expect=["[STOPPED]", "was revoked"], check=lambda s: s["log"] == []),
]
if WINDOWS:  # gets adb from Google and checks its signature
    TESTS.append(dict(name="adb from Google", phones={}, real_adb=True, expect=["Getting the phone connection tool (adb) from Google", "This PC is ready"]))

with concurrent.futures.ThreadPoolExecutor(4) as pool:
    results = list(pool.map(lambda t: run(**t), TESTS))
failed = 0
for name, problems, out, status in results:
    print(("FAIL " if problems else "ok   ") + name, flush=True)
    if problems:
        failed += 1; print("   " + "\n   ".join(problems) + f"\n   exit {status}\n" + out)
if "-v" in sys.argv: print(results[0][2])
print(f"{len(results)} tests, {failed} failed")
sys.exit(1 if failed else 0)
