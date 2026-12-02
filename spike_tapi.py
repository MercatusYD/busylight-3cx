"""Spike: read the 3CX Multi-Line TAPI lines via TAPI 3 (COM) and log call states.

Part 1: enumerate addresses (line devices) + their service providers.
Part 2: subscribe to TE_CALLSTATE and log every state change for N seconds.
"""

import sys
import time
import traceback

import pythoncom
import win32com.client

TE_CALLSTATE = 0x0008
TE_CALLNOTIFICATION = 0x0004

STATE = {
    0: "IDLE",
    1: "OFFERING",
    2: "DIALTONE",
    4: "DIALTONE?",
    8: "DIALING",
    16: "RINGBACK",
    32: "CONNECTED",
    64: "DISCONNECTED",
    128: "OFFERED?",
    256: "ONHOLD",
    512: "ONHOLDPENDTRANSFER",
    1024: "ONHOLDPENDCONF",
    2048: "ONHOLDPEND",
    4096: "UNKNOWN",
    8192: "BUSY",
    16384: "NOANSWER",
    32768: "PROCEEDING",
}


def state_name(v):
    names = []
    for bit, nm in sorted(STATE.items()):
        if v & bit:
            names.append(nm)
    return "+".join(names) if names else f"0x{v:x}"


class TapiEvents:
    def OnEvent(self, TapiEvent, pEvent):
        try:
            ev = win32com.client.Dispatch(pEvent)
        except Exception as exc:  # noqa: BLE001
            print(f"[{time.strftime('%H:%M:%S')}] event 0x{TapiEvent:x} (no dispatch: {exc})", flush=True)
            return
        stamp = time.strftime("%H:%M:%S")
        if TapiEvent == TE_CALLSTATE:
            try:
                st = int(ev.State)
            except Exception:  # noqa: BLE001
                st = -1
            number = name = ""
            try:
                call = ev.Call
                number = call.get_CallInfoString(1)  # CIS_CALLEDIDNUMBER
                name = call.get_CallInfoString(2)    # CIS_CALLEDIDNAME
            except Exception:  # noqa: BLE001
                pass
            print(f"[{stamp}] CALLSTATE {state_name(st)} nr={number!r} name={name!r}", flush=True)
        elif TapiEvent == TE_CALLNOTIFICATION:
            print(f"[{stamp}] CALLNOTIFICATION (neuer Call am Adress-Objekt)", flush=True)
        else:
            print(f"[{stamp}] event 0x{TapiEvent:x}", flush=True)


def main():
    seconds = int(sys.argv[1]) if len(sys.argv) > 1 else 60

    tapi = win32com.client.Dispatch("TAPI.TAPI.1")
    tapi.Initialize()
    print("TAPI initialisiert.", flush=True)

    addrs = tapi.Addresses
    print("Addresses-Objekt:", type(addrs), flush=True)
    try:
        count = addrs.Count
    except Exception:  # noqa: BLE001
        count = None
    print("Count:", count, flush=True)

    if count is None:
        try:
            count = len(list(addrs))
        except Exception as exc:  # noqa: BLE001
            print("kann Count nicht lesen:", exc, flush=True)
            count = 0

    for i in range(count):
        try:
            addr = addrs.Item(i)
        except Exception as exc:  # noqa: BLE001
            print(f"  Item({i}) Fehler: {exc}", flush=True)
            continue
        info = {}
        for attr in ("AddressName", "ServiceProviderName", "DialableAddress"):
            try:
                info[attr] = getattr(addr, attr)
            except Exception:  # noqa: BLE001
                info[attr] = "?"
        print(f"  [{i}] {info}", flush=True)

    tapi.EventFilter = TE_CALLSTATE | TE_CALLNOTIFICATION
    print(f"EventFilter gesetzt (0x{tapi.EventFilter:x}), lausche {seconds}s ...", flush=True)

    end = time.time() + seconds
    while time.time() < end:
        pythoncom.PumpWaitingMessages()
        time.sleep(0.2)
    print("Ende.", flush=True)


if __name__ == "__main__":
    try:
        main()
    except Exception:  # noqa: BLE001
        traceback.print_exc()
