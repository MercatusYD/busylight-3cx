"""Spike: prove the Kuando Busylight Omega HID chain works on this PC (Windows 11).

Writes red -> green -> off with keepalive, and reports exactly which device was opened.
"""

import time
import traceback

from busylight_core import Light

print("Enumerating lights ...")
lights = Light.all_lights()
for i, l in enumerate(lights):
    print(f"  [{i}] {l.name!r}  vendor={l.vendor()!r}  vid/pid={l.hardware.vendor_id:#06x}:{l.hardware.product_id:#06x}")

if not lights:
    raise SystemExit("NO LIGHT FOUND")

light = lights[0]
print("Using:", light.name, "| platform attr:", getattr(light, "platform", "?"))

try:
    print("-> red")
    light.on((255, 0, 0))
    time.sleep(4)
    print("-> green")
    light.on((0, 255, 0))
    time.sleep(4)
    print("-> off")
    light.off()
    time.sleep(1)
    print("HID CHAIN OK")
except Exception as exc:  # noqa: BLE001
    print("FAILED:", type(exc).__name__, exc)
    traceback.print_exc()
