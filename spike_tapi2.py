"""Spike: 3CX Multi-Line TAPI call-state monitor via TAPI 2.x (ctypes).

Model used here is the one we will port to C# (P/Invoke, monitor mode, no window).
Usage:  python spike_tapi2.py [seconds] [logfile]
"""

import ctypes as C
import sys
import time
from ctypes import wintypes as W

tapi = C.WinDLL("tapi32", use_last_error=True)

LINE_ADDRESSSTATE, LINE_CALLINFO, LINE_CALLSTATE, LINE_CLOSE = 0, 1, 2, 3
LINE_LINEDEVSTATE, LINE_REPLY, LINE_REQUEST = 8, 12, 13

CALLSTATE = {
    0x00000001: "IDLE", 0x00000002: "OFFERING", 0x00000004: "ACCEPTED",
    0x00000008: "DIALTONE", 0x00000010: "DIALING", 0x00000020: "RINGBACK",
    0x00000040: "BUSY", 0x00000080: "SPECIALINFO", 0x00000100: "CONNECTED",
    0x00000200: "PROCEEDING", 0x00000400: "ONHOLD", 0x00000800: "ONHOLDPENDTRANSFER",
    0x00001000: "ONHOLDPENDCONF", 0x00002000: "DISCONNECTED", 0x00008000: "UNKNOWN",
}

LINECALLPRIVILEGE_MONITOR = 0x00000002
LINEMEDIAMODE_UNKNOWN = 0x00000010
LINEMEDIAMODE_INTERACTIVEVOICE = 0x00000004
LINEMEDIAMODE_AUTOMATEDVOICE = 0x00000008
TAPI_VERSION_2_2 = 0x00020002
LINECALLSTATE_ALL = 0x0000FFFF
LINEDEVSTATE_ALL = 0xFFFFFFFF
LINEADDRESSSTATE_ALL = 0xFFFFFFFF

LOG = None


ULONG_PTR = C.c_size_t  # DWORD_PTR equivalent


def out(msg):
    line = f"[{time.strftime('%H:%M:%S')}] {msg}"
    print(line, flush=True)
    if LOG:
        LOG.write(line + "\n")
        LOG.flush()


LINECALLBACK = C.WINFUNCTYPE(None, W.DWORD, W.DWORD, ULONG_PTR, ULONG_PTR, ULONG_PTR, ULONG_PTR)

tapi.lineInitialize.argtypes = [C.POINTER(W.HANDLE), W.HINSTANCE, LINECALLBACK, W.LPCSTR, C.POINTER(W.DWORD)]
tapi.lineInitialize.restype = W.LONG
tapi.lineGetDevCaps.argtypes = [W.HANDLE, W.DWORD, W.DWORD, W.DWORD, C.c_void_p]
tapi.lineGetDevCaps.restype = W.LONG
tapi.lineOpen.argtypes = [W.HANDLE, W.DWORD, C.POINTER(W.HANDLE), W.DWORD, W.DWORD, ULONG_PTR,
                          W.DWORD, W.DWORD, C.c_void_p]
tapi.lineOpen.restype = W.LONG
tapi.lineSetStatusMessages.argtypes = [W.HANDLE, W.DWORD, W.DWORD, W.DWORD]
tapi.lineSetStatusMessages.restype = W.LONG
tapi.lineGetCallInfo.argtypes = [W.HANDLE, C.c_void_p]
tapi.lineGetCallInfo.restype = W.LONG
tapi.lineGetLineDevStatus.argtypes = [W.HANDLE, C.c_void_p]
tapi.lineGetLineDevStatus.restype = W.LONG


def read_str(buf, size_off, off_off):
    size = C.c_uint32.from_buffer(buf, size_off).value
    off = C.c_uint32.from_buffer(buf, off_off).value
    if not size or not off or off + size > len(buf):
        return ""
    raw = bytes(buf[off:off + size])
    return raw.split(b"\x00")[0].decode("cp1252", "replace")


def caller_id(ht_call):
    """lineGetCallInfo -> (CallerID number, CallerID name). Offsets per LINE_CALLINFO layout."""
    buf = C.create_string_buffer(8192)
    C.c_uint32.from_buffer(buf, 0).value = len(buf)
    if tapi.lineGetCallInfo(ht_call, buf) != 0:
        return "", ""
    return read_str(buf, 112, 116), read_str(buf, 120, 124)


def on_line_msg(dw_device, dw_msg, dw_instance, p1, p2, p3):
    try:
        if dw_msg == LINE_CALLSTATE:
            state = int(p2)
            name = CALLSTATE.get(state, hex(state))
            num, cname = caller_id(p1)
            extra = f" nr={num!r} name={cname!r}" if (num or cname) else ""
            out(f"CALLSTATE  htCall={p1} -> {name} (0x{state:x}){extra}")
        elif dw_msg == LINE_CALLINFO:
            out(f"CALLINFO   htCall={p1} changed")
        elif dw_msg == LINE_ADDRESSSTATE:
            out(f"ADDRSTATE  htLine={p1} state=0x{p2:x}")
        elif dw_msg == LINE_LINEDEVSTATE:
            out(f"LINEDEVSTATE htLine={p1} state=0x{p2:x} p3={p3}")
        elif dw_msg == LINE_REPLY:
            out(f"REPLY      req={p1} result={int(p2)}")
        elif dw_msg == LINE_REQUEST:
            out(f"REQUEST    htCall={p1} req=0x{p2:x}")
        else:
            out(f"msg={dw_msg} p1={p1} p2={p2} p3={p3}")
    except Exception as exc:  # noqa: BLE001
        print("callback error:", exc, flush=True)


def main():
    global LOG
    seconds = int(sys.argv[1]) if len(sys.argv) > 1 else 20
    if len(sys.argv) > 2:
        LOG = open(sys.argv[2], "a", buffering=1)

    cb = LINECALLBACK(on_line_msg)  # keep reference alive!

    hlineapp = W.HANDLE()
    num_devs = W.DWORD(0)
    rc = tapi.lineInitialize(C.byref(hlineapp), None, cb, b"3CX Busylight Bridge", C.byref(num_devs))
    out(f"lineInitialize rc={rc} devs={num_devs.value} hApp={hlineapp.value}")
    if rc != 0:
        return

    target = None
    for dev in range(num_devs.value):
        buf = C.create_string_buffer(16384)
        C.c_uint32.from_buffer(buf, 0).value = len(buf)
        rc = tapi.lineGetDevCaps(hlineapp, dev, TAPI_VERSION_2_2, 0, buf)
        total = C.c_uint32.from_buffer(buf, 0).value
        needed = C.c_uint32.from_buffer(buf, 4).value
        used = C.c_uint32.from_buffer(buf, 8).value
        provider = read_str(buf, 12, 16)
        line_name = read_str(buf, 32, 36)
        media_modes = C.c_uint32.from_buffer(buf, 60).value
        out(f"  dev {dev}: rc={rc} total={total} needed={needed} used={used} "
            f"provider={provider!r} lineName={line_name!r} mediaModes=0x{media_modes:x}"
            if media_modes is not None else
            f"  dev {dev}: rc={rc} total={total} needed={needed} used={used} "
            f"provider={provider!r} lineName={line_name!r}")
        if rc == 0 and ("3CX" in provider or "3CX" in line_name):
            target = dev

    if target is None:
        out("Keine 3CX-Leitung gefunden.")
        return

    ht_line = W.HANDLE()
    for modes in (LINEMEDIAMODE_INTERACTIVEVOICE | LINEMEDIAMODE_AUTOMATEDVOICE | LINEMEDIAMODE_UNKNOWN,
                  LINEMEDIAMODE_UNKNOWN,
                  LINEMEDIAMODE_INTERACTIVEVOICE):
        rc = tapi.lineOpen(hlineapp, target, C.byref(ht_line), TAPI_VERSION_2_2, 0, 0,
                           LINECALLPRIVILEGE_MONITOR, modes, None)
        out(f"lineOpen(dev={target}, modes=0x{modes:x}) rc={rc} htLine={ht_line.value}")
        if rc == 0:
            break
    if rc != 0:
        return

    rc = tapi.lineSetStatusMessages(ht_line, 0xFFFFFFFF, 0xFFFFFFFF, 0x0000B77F)
    out(f"lineSetStatusMessages rc={rc}")

    out(f"Mithoeren {seconds}s - jetzt bitte einen Testanruf machen ...")
    end = time.time() + seconds
    while time.time() < end:
        time.sleep(0.25)
    out("Ende.")


if __name__ == "__main__":
    main()
