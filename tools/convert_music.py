import os, sys
import soundfile as sf

src_dir = r"D:\PlantsVsZombies.NET\DotNETPvZ_DX_PC\bin\Release\netcoreapp3.1\Content\music"
dst_dir = r"D:\PlantsVsZombies.NET\DotNETPvZ_DX_PC\bin\Release\netcoreapp3.1\Content\music_wav"
os.makedirs(dst_dir, exist_ok=True)

for name in sorted(os.listdir(src_dir)):
    if not name.lower().endswith(".ogg"):
        continue
    base = os.path.splitext(name)[0]
    src = os.path.join(src_dir, name)
    dst = os.path.join(dst_dir, base + ".wav")
    data, sr = sf.read(src, dtype="int16", always_2d=True)
    sf.write(dst, data, sr, subtype="PCM_16")
    # 读取原 xnb,把内嵌的 .ogg 文件名替换为等长的 .wav
    with open(os.path.join(src_dir, base + ".xnb"), "rb") as f:
        xnb = f.read()
    assert (base + ".ogg").encode() in xnb, base
    patched = xnb.replace((base + ".ogg").encode(), (base + ".wav").encode())
    with open(os.path.join(dst_dir, base + ".xnb"), "wb") as f:
        f.write(patched)
    print(f"{base}: {len(data)/sr:.1f}s, {sr}Hz, {data.shape[1]}ch -> {os.path.getsize(dst)/1048576:.1f} MB")
