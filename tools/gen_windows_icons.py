from PIL import Image
import os

SRC = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "app_icon.png")
ASSETS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "windows", "NearLink.Windows", "Assets")

os.makedirs(ASSETS, exist_ok=True)

img = Image.open(SRC).convert("RGBA")

def square_crop(im):
    w, h = im.size
    size = min(w, h)
    left = (w - size) // 2
    top = (h - size) // 2
    return im.crop((left, top, left + size, top + size))

def save_png(im, path, size):
    sq = square_crop(im.resize((size, size), Image.LANCZOS))
    sq.save(path, "PNG")

# WinUI package manifest logo assets (scale-100 and scale-200)
assets = {
    "StoreLogo.png": 50,
    "Square44x44Logo.scale-200.png": 88,
    "Square150x150Logo.scale-200.png": 300,
    "Wide310x150Logo.scale-200.png": None,  # wide, handled below
    "SplashScreen.png": 620,
    "LockScreenLogo.scale-200.png": 240,
}

for name, size in assets.items():
    if name == "Wide310x150Logo.scale-200.png":
        wide = img.resize((620, 300), Image.LANCZOS)
        wide.save(os.path.join(ASSETS, name), "PNG")
    else:
        save_png(img, os.path.join(ASSETS, name), size)
    print("wrote", name)

# Square44x44 targetsize altform assets (unplated/lightunplated)
for name, sz in [
    ("Square44x44Logo.targetsize-24_altform-unplated.png", 24),
    ("Square44x44Logo.targetsize-48_altform-lightunplated.png", 48),
]:
    save_png(img, os.path.join(ASSETS, name), sz)
    print("wrote", name)

# Multi-size ICO for the desktop window icon / taskbar
ico_sizes = [16, 32, 48, 64, 128, 256]
ico_images = []
for s in ico_sizes:
    sq = square_crop(img.resize((s, s), Image.LANCZOS))
    ico_images.append(sq)
ico_path = os.path.join(ASSETS, "AppIcon.ico")
ico_images[0].save(ico_path, "ICO", sizes=[(im.width, im.height) for im in ico_images], append_images=ico_images[1:])
print("wrote", ico_path)

print("All Windows icon assets generated from app_icon.png")
