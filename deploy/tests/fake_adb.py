"""Pretends to be adb with phones on the cable, for test_enroll_phones.py. State is kept in a JSON file."""
import json, os, sys, urllib.request

path = os.environ["FAKE_ADB_STATE"]
state = json.load(open(path))
args = sys.argv[1:]
state["log"].append(args)


def done(text="", code=0):
    json.dump(state, open(path, "w"))
    if text:
        print(text)
    sys.exit(code)


if args == ["start-server"]:
    print("* daemon not running; starting now at tcp:5037", file=sys.stderr)
    done()
if args == ["devices"]:
    done("List of devices attached\n" + "".join(f"{s}\t{p['state']}\n" for s, p in state["phones"].items()))

assert args[0] == "-s", args
serial, phone, args = args[1], state["phones"][args[1]], args[2:]
if args[0] == "install":
    size = os.path.getsize(args[-1])
    if phone.get("install") == "restricted":
        done("adb: failed to install: Failure [INSTALL_FAILED_USER_RESTRICTED: Install canceled by user]", 1)
    done(f"Performing Streamed Install\nSuccess {size}")

assert args[:2] == ["shell", "-n"], args
args = " ".join(args[2:]).split()  # adb joins the words and the phone splits them again
line = " ".join(args)
if line == "getprop ro.product.manufacturer":
    done("motorola")
if line == "getprop ro.product.model":
    done("moto g45 5G")
if line == "getprop ro.serialno":
    done(phone.get("serial", serial))
if line == "dumpsys device_policy":
    owner = phone.get("owner")
    done("Current Device Policy Manager state:\n" + (f"  Device Owner: \n    admin=ComponentInfo{{{owner}/{owner}.AdminReceiver}}\n    name=\n" if owner else "  Encryption Status: per-user\n"))
if line == "dumpsys account":
    done(f"User UserInfo{{0:Owner:c13}}:\n  Accounts: {phone.get('accounts', 0)}\n")
if line.startswith("settings put "):
    phone.setdefault("flags", {})[args[3]] = args[4]
    done()
if line.startswith("settings get "):
    done(phone.get("flags", {}).get(args[3], "1"))
if line.startswith("dpm set-device-owner "):
    if phone.get("flags", {}).get("device_provisioned") != "0":
        done("java.lang.IllegalStateException: Trying to set the device owner, but the device is already provisioned.", 1)
    phone["owner"] = args[2].split("/")[0]
    done("Success: Device owner set to package " + args[2])
if line.startswith("am broadcast -a com.webapp.mdmagent.CONFIGURE -n com.webapp.mdmagent/.ConfigReceiver "):
    if not phone.get("offline") and not phone.get("enrolled"):
        body = {"enrollmentToken": args[args.index("enrollment_token") + 1],
                "device": {"serial": phone.get("serial", serial), "manufacturer": "motorola", "model": "moto g45 5G", "androidVersion": "15"}}
        r = urllib.request.Request(args[args.index("server_url") + 1] + "/api/agent/enroll", json.dumps(body).encode(), {"Content-Type": "application/json"})
        urllib.request.urlopen(r).read()
        phone["enrolled"] = True
    done("Broadcasting: Intent\nBroadcast completed: result=0")
done("unknown command: " + line, 1)
