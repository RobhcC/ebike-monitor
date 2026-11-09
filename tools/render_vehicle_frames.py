"""离线渲染车辆帧序列。

用法: python render_vehicle_frames.py [--frames 24] [--colors white,black,blue,red,green]

产物: src/EbikeMonitor.App/Images/Vehicle/<color>_<NN>.png
      24 帧 x 5 色 = 120 张，约 17 MB，原样打进 App 包。

依赖: headless Edge（用 SwiftShader 软件渲染，不需要独显）。
"""
import argparse
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
APP = os.path.join(ROOT, "src", "EbikeMonitor.App")
SRC = os.path.join(APP, "Raw")
OUT = os.path.join(APP, "Images", "Vehicle")
assert os.path.exists(os.path.join(SRC, "vehicle.html")), SRC

THREE = os.path.join(SRC, "vendor", "three.min.js")
VEHICLE = os.path.join(SRC, "vehicle.html")

EDGE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"

COLORS = {
    "white": "#f2f4f8",
    "black": "#3a3a3c",
    "blue": "#007aff",
    "red": "#ff453a",
    "green": "#30d158",
}


def render(html_path, out_png, width, height, extra):
    args = [
        EDGE,
        "--headless=new",
        "--disable-gpu",
        "--enable-unsafe-swiftshader",
        "--use-angle=swiftshader",
        "--hide-scrollbars",
        "--force-device-scale-factor=1",
        "--window-size=%d,%d" % (width, height),
        "--virtual-time-budget=9000",
        "--screenshot=" + out_png,
        "file:///" + html_path.replace("\\", "/") + extra,
    ]
    r = subprocess.run(args, capture_output=True, timeout=180)
    if not os.path.exists(out_png):
        print("  FAIL", r.returncode, r.stderr.decode("utf-8", "replace")[:300])
        return False
    return True


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--frames", type=int, default=24)
    ap.add_argument("--colors", default="white,black,blue,red,green")
    ap.add_argument("--size", default="640x640")
    args = ap.parse_args()

    w, h = [int(v) for v in args.size.lower().split("x")]
    os.makedirs(OUT, exist_ok=True)

    html = open(VEHICLE, encoding="utf-8").read()
    three = open(THREE, encoding="utf-8").read()
    html = html.replace("/*__THREE__*/", three)

    # 预渲染模式：不显示 HUD，纯画面
    html = html.replace("var SHOT = params.has('shot');",
                        "var SHOT = params.has('shot'); var PRERENDER = params.has('prerender');")
    html = html.replace(
        ".hud { position: absolute; left: 0; right: 0; pointer-events: none; }",
        ".hud { position: absolute; left: 0; right: 0; pointer-events: none; }"
        "body.prerender .hud { display: none; }")

    page = os.path.join(HERE, "_render.html")
    open(page, "w", encoding="utf-8").write(html)
    print("preview page:", page, "(safe to delete)")

    total = 0
    for key in args.colors.split(","):
        key = key.strip().lower()
        if key not in COLORS:
            print("skip unknown color", key)
            continue
        hexcolor = COLORS[key]

        for i in range(args.frames):
            yaw = round(i * 360.0 / args.frames, 2)
            out = os.path.join(OUT, "%s_%02d.png" % (key, i))
            ok = render(
                page, out, w, h,
                "?shot=1&img=1&prerender=1&noenv=1&yaw=%.3f&pitch=1.27&zoom=3.55&paint=%s"
                % (yaw, hexcolor))
            if ok:
                total += 1
                print("  %s_%02d.png  yaw=%.1f" % (key, i, yaw))
            else:
                print("  FAIL %s_%02d" % (key, i))

    print("done: %d frames -> %s" % (total, OUT))
    return 0 if total else 1


if __name__ == "__main__":
    sys.exit(main())
