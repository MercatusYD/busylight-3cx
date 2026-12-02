"""Dump reference Kuando command frames from busylight-core (ground truth for the C# port)."""

from busylight_core.vendors.kuando.implementation import OpCode, Ring, State

KEEPALIVE_SECONDS = 15


def frame(on_color=None, keepalive=False):
    st = State()
    if keepalive:
        st.steps[0].keep_alive(KEEPALIVE_SECONDS)
    elif on_color is not None:
        st.steps[0].jump(on_color)
    return bytes(st)


cases = {
    "off": frame(on_color=(0, 0, 0)),
    "red": frame(on_color=(255, 0, 0)),
    "green": frame(on_color=(0, 255, 0)),
    "amber": frame(on_color=(255, 191, 0)),
    "keepalive15": frame(keepalive=True),
}
for name, payload in cases.items():
    print(f"{name:12s} len={len(payload)} payload={payload.hex()}")
    print(f"{'':12s} with-report-id=00{payload.hex()}")
    print(f"{'':12s} word0=0x{int.from_bytes(payload[0:8], 'big'):016x} footer=0x{int.from_bytes(payload[56:64], 'big'):016x}")

# extra sanity: what does a keepalive+color combination look like?
st = State()
st.steps[0].jump((255, 0, 0), on_time=0, off_time=0)
st.steps[0].keep_alive(KEEPALIVE_SECONDS)
print("jump-then-keepalive word0=0x" + format(int.from_bytes(bytes(st)[0:8], "big"), "016x"))
print("opcodes:", {o.name: hex(o.value) for o in OpCode}, "| ringtones:", {r.name: r.value for r in Ring})
