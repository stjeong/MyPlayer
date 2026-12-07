# MyPlayer 아이콘 생성 (동영상 + 음악 + 이미지)
#  - 바탕: 둥근 사각형, 파랑→보라 대각선 그라데이션
#  - 이미지: 아래쪽 반투명 산 능선과 오른쪽 위 해(풍경 사진 느낌) — 32px 이상
#  - 동영상: 가운데 흰 재생 삼각형(주 상징)
#  - 음악: 오른쪽 아래 주황 원형 배지 안의 흰 8분음표(모든 크기. 16~20px은 크게 그려 제목 줄에서도 보이게)
# 사용법: python make_icon.py <출력.ico> <미리보기.png>
import io, struct, sys
from PIL import Image, ImageDraw, ImageFilter

SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
TOP_LEFT, BOTTOM_RIGHT = (0x3D, 0x8B, 0xFF), (0x7B, 0x2F, 0xF7)
BADGE_TOP, BADGE_BOTTOM = (0xFF, 0xB0, 0x3B), (0xFF, 0x6A, 0x3D)


def gradient(S, c1, c2):
    g = Image.new('RGBA', (S, S))
    px = g.load()
    for y in range(S):
        for x in range(S):
            t = (x + y) / (2 * (S - 1))
            px[x, y] = tuple(int(a + (b - a) * t) for a, b in zip(c1, c2)) + (255,)
    return g


def layer(S):
    return Image.new('RGBA', (S, S), (0, 0, 0, 0))


def render(n):
    ss = 8 if n < 64 else 4
    S = n * ss
    margin = S * (0.03 if n <= 24 else 0.05)
    radius = S * 0.22
    show_scene = n >= 32
    show_badge = True
    tiny = n <= 20

    # 바탕
    mask = Image.new('L', (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle([margin, margin, S - margin, S - margin], radius, fill=255)
    img = layer(S)
    img.paste(gradient(S, TOP_LEFT, BOTTOM_RIGHT), (0, 0), mask)

    # 이미지 상징: 해 + 산 능선(바탕 모양으로 잘라 냄)
    if show_scene:
        scene = layer(S)
        d = ImageDraw.Draw(scene)
        sun_r = S * 0.075
        sx, sy = S * 0.74, S * 0.25
        d.ellipse([sx - sun_r, sy - sun_r, sx + sun_r, sy + sun_r], fill=(255, 214, 92, 255))
        d.polygon([(0, S * 0.80), (S * 0.30, S * 0.56), (S * 0.50, S * 0.72), (S * 0.70, S * 0.52), (S, S * 0.82), (S, S), (0, S)],
                  fill=(255, 255, 255, 70))
        d.polygon([(0, S * 0.90), (S * 0.22, S * 0.74), (S * 0.45, S * 0.86), (S * 0.75, S * 0.70), (S, S * 0.88), (S, S), (0, S)],
                  fill=(255, 255, 255, 95))
        clip = layer(S)
        clip.paste(scene, (0, 0), mask)
        img = Image.alpha_composite(img, clip)

    # 동영상 상징: 재생 삼각형(둥근 모서리) + 그림자
    k = 0.52 if tiny else (0.56 if n <= 24 else (0.50 if n < 48 else 0.46))
    h = S * k
    w = h * 0.88
    cx = S * 0.5 + w * 0.10 - (S * (0.08 if tiny else 0.04))
    cy = S * 0.5 - (S * (0.07 if tiny else 0.03))
    tri = [(cx - w / 2, cy - h / 2), (cx - w / 2, cy + h / 2), (cx + w / 2, cy)]
    rr = S * 0.035
    shadow = layer(S)
    sd = ImageDraw.Draw(shadow)
    off = S * 0.015
    sd.polygon([(x, y + off) for x, y in tri], fill=(20, 0, 60, 110))
    shadow = shadow.filter(ImageFilter.GaussianBlur(S * 0.02))
    img = Image.alpha_composite(img, shadow)
    d = ImageDraw.Draw(img)
    d.polygon(tri, fill=(255, 255, 255, 255))
    d.line(tri + [tri[0]], fill=(255, 255, 255, 255), width=int(rr * 2), joint='curve')
    for x, y in tri:
        d.ellipse([x - rr, y - rr, x + rr, y + rr], fill=(255, 255, 255, 255))

    # 음악 상징: 오른쪽 아래 원형 배지 + 8분음표
    if show_badge:
        br = S * (0.20 if n >= 48 else (0.23 if n > 20 else 0.27))
        bx, by = (S - br * 1.0, S - br * 1.0) if tiny else (S - margin - br * 1.08, S - margin - br * 1.08)
        ring = S * (0.045 if tiny else 0.022)
        badge_mask = Image.new('L', (S, S), 0)
        ImageDraw.Draw(badge_mask).ellipse([bx - br, by - br, bx + br, by + br], fill=255)
        # 바탕과 구분되도록 흰 테두리
        rim = layer(S)
        ImageDraw.Draw(rim).ellipse([bx - br - ring, by - br - ring, bx + br + ring, by + br + ring], fill=(255, 255, 255, 255))
        img = Image.alpha_composite(img, rim)
        badge = layer(S)
        badge.paste(gradient(S, BADGE_TOP, BADGE_BOTTOM), (0, 0), badge_mask)
        img = Image.alpha_composite(img, badge)

        d = ImageDraw.Draw(img)
        # 8분음표: 기울어진 타원 머리 + 기둥 + 깃발
        u = br / 1.0
        head_w, head_h = u * 0.62, u * 0.46
        hx, hy = bx - u * 0.18, by + u * 0.38
        note = layer(S)
        nd = ImageDraw.Draw(note)
        nd.ellipse([hx - head_w / 2, hy - head_h / 2, hx + head_w / 2, hy + head_h / 2], fill=(255, 255, 255, 255))
        note = note.rotate(20, center=(hx, hy), resample=Image.BICUBIC)
        nd = ImageDraw.Draw(note)
        stem_w = u * 0.14
        stem_x = hx + head_w / 2 - stem_w * 0.9
        top_y = by - u * 0.62
        nd.rectangle([stem_x, top_y, stem_x + stem_w, hy - head_h * 0.1], fill=(255, 255, 255, 255))
        nd.polygon([(stem_x + stem_w * 0.5, top_y), (stem_x + u * 0.55, top_y + u * 0.30),
                    (stem_x + u * 0.50, top_y + u * 0.52), (stem_x + stem_w * 0.5, top_y + u * 0.30)], fill=(255, 255, 255, 255))
        img = Image.alpha_composite(img, note)

    return img.resize((n, n), Image.LANCZOS)


def bmp_entry(im):
    # 32비트 BGRA DIB + AND 마스크(호환성: 작은 크기는 BMP로 저장)
    n = im.size[0]
    px = im.load()
    xor = bytearray()
    for y in range(n - 1, -1, -1):
        for x in range(n):
            r, g, b, a = px[x, y]
            xor += bytes((b, g, r, a))
    row = ((n + 31) // 32) * 4
    andmask = bytes(row * n)
    header = struct.pack('<IiiHHIIiiII', 40, n, n * 2, 1, 32, 0, len(xor) + len(andmask), 0, 0, 0, 0)
    return header + bytes(xor) + andmask


def png_entry(im):
    b = io.BytesIO()
    im.save(b, 'PNG')
    return b.getvalue()


def main(out_ico, preview):
    imgs = {n: render(n) for n in SIZES}
    blobs = [(n, png_entry(imgs[n]) if n >= 64 else bmp_entry(imgs[n])) for n in SIZES]
    data = struct.pack('<HHH', 0, 1, len(blobs))
    offset = 6 + 16 * len(blobs)
    body = b''
    for n, blob in blobs:
        data += struct.pack('<BBBBHHII', n % 256, n % 256, 0, 0, 1, 32, len(blob), offset + len(body))
        body += blob
    open(out_ico, 'wb').write(data + body)

    # 미리보기: 밝은/어두운 배경 위에 각 크기
    W = sum(SIZES) + 20 * (len(SIZES) + 1)
    pv = Image.new('RGBA', (W, 2 * (256 + 40)), (255, 255, 255, 255))
    ImageDraw.Draw(pv).rectangle([0, 296, W, 592], fill=(32, 32, 32, 255))
    x = 20
    for n in SIZES:
        for y0 in (20, 316):
            pv.alpha_composite(imgs[n], (x, y0 + 256 - n))
        x += n + 20
    pv.save(preview)


main(sys.argv[1], sys.argv[2])
