"""Cuts the game parts the mod reuses (the power lever and its frame, the lift button) out of the exports made by the
"partexport" test, keeping only the patch of each 4096 texture sheet the part uses, with its UVs moved to match.

usage: python crop_parts.py <export folder> <output folder>
"""
import os
import struct
import sys
import zlib

PARTS = {  # part: the texture sheet export it is drawn from
    "PowerLever": "PowerLever_0_MainTex.png",
    "PowerLeverBase": "PowerLeverBase_0_MainTex.png",
    "LiftButton": "LiftButton_0_MainTex.png",
}
PAD = 4  # pixels kept around the used patch, so filtering at its edge stays clean


def read_png(path):
    """Reads the plain 8-bit RGB pictures the test writes (one IDAT run, no row filters)."""
    data = open(path, "rb").read()
    pos, idat, w, h = 8, b"", 0, 0
    while pos < len(data):
        n, kind = struct.unpack(">I4s", data[pos:pos + 8])
        body = data[pos + 8:pos + 8 + n]
        if kind == b"IHDR":
            w, h, depth, color = struct.unpack(">IIBB", body[:10])
            assert depth == 8 and color == 2, (depth, color)
        elif kind == b"IDAT":
            idat += body
        pos += 12 + n
    raw = zlib.decompress(idat)
    stride = w * 3 + 1
    rows = []
    for y in range(h):
        row = raw[y * stride:(y + 1) * stride]
        assert row[0] == 0, "row filter"
        rows.append(row[1:])
    return w, h, rows


def write_png(path, w, h, rows):
    raw = b"".join(b"\x00" + r for r in rows)

    def chunk(kind, body):
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body) & 0xFFFFFFFF)

    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n")
        f.write(chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)))
        f.write(chunk(b"IDAT", zlib.compress(raw, 9)))
        f.write(chunk(b"IEND", b""))


def read_mesh(path):
    d = open(path, "rb").read()
    p = 0

    def ints(n):
        nonlocal p
        v = struct.unpack_from("<%di" % n, d, p)
        p += 4 * n
        return list(v)

    def floats(n):
        nonlocal p
        v = struct.unpack_from("<%df" % n, d, p)
        p += 4 * n
        return list(v)

    nv = ints(1)[0]; verts = floats(nv * 3)
    nn = ints(1)[0]; normals = floats(nn * 3)
    nu = ints(1)[0]; uvs = floats(nu * 2)
    parts = []
    for _ in range(ints(1)[0]):
        parts.append(ints(ints(1)[0]))
    return verts, normals, uvs, parts


def write_mesh(path, verts, normals, uvs, parts):
    with open(path, "wb") as f:
        f.write(struct.pack("<i", len(verts) // 3)); f.write(struct.pack("<%df" % len(verts), *verts))
        f.write(struct.pack("<i", len(normals) // 3)); f.write(struct.pack("<%df" % len(normals), *normals))
        f.write(struct.pack("<i", len(uvs) // 2)); f.write(struct.pack("<%df" % len(uvs), *uvs))
        f.write(struct.pack("<i", len(parts)))
        for t in parts:
            f.write(struct.pack("<i", len(t))); f.write(struct.pack("<%di" % len(t), *t))


def islands(uvs, parts):
    """Triangles joined by shared vertices: each patch of the picture the part uses (UV seams already split vertices)."""
    n = len(uvs) // 2
    parent = list(range(n))

    def find(a):
        while parent[a] != a:
            parent[a] = parent[parent[a]]
            a = parent[a]
        return a

    for t in parts:
        for i in range(0, len(t), 3):
            a, b, c = find(t[i]), find(t[i + 1]), find(t[i + 2])
            parent[b] = a; parent[find(c)] = a
    groups = {}
    for v in range(n):
        groups.setdefault(find(v), []).append(v)
    return list(groups.values())


def main(src, out):
    os.makedirs(out, exist_ok=True)
    for part, sheet in PARTS.items():
        verts, normals, uvs, parts = read_mesh(os.path.join(src, part + ".mesh"))
        w, h, rows = read_png(os.path.join(src, sheet))
        # Each patch's pixel box (rows counted from the top of the picture, where v = 1).
        boxes = []
        for g in islands(uvs, parts):
            us = [uvs[2 * v] for v in g]; vs = [uvs[2 * v + 1] for v in g]
            x0 = max(0, int(min(us) * w) - PAD); x1 = min(w, int(max(us) * w) + 1 + PAD)
            y0 = max(0, int((1 - max(vs)) * h) - PAD); y1 = min(h, int((1 - min(vs)) * h) + 1 + PAD)
            boxes.append([g, x0, y0, x1, y1])
        # Overlapping boxes share pixels: merge them so each is cut once.
        merged = True
        while merged:
            merged = False
            for i in range(len(boxes)):
                for j in range(i + 1, len(boxes)):
                    a, b = boxes[i], boxes[j]
                    if a[1] < b[3] and b[1] < a[3] and a[2] < b[4] and b[2] < a[4]:
                        boxes[i] = [a[0] + b[0], min(a[1], b[1]), min(a[2], b[2]), max(a[3], b[3]), max(a[4], b[4])]
                        del boxes[j]
                        merged = True
                        break
                if merged:
                    break
        # Shelf packing, tallest first, into a sheet as wide as the widest patch or 1024.
        boxes.sort(key=lambda b: -(b[4] - b[2]))
        sheet_w = max(1024, max(b[3] - b[1] for b in boxes))
        x = y = shelf = 0
        placed = []
        for b in boxes:
            bw, bh = b[3] - b[1], b[4] - b[2]
            if x + bw > sheet_w:
                x, y, shelf = 0, y + shelf, 0
            placed.append((b, x, y))
            x += bw; shelf = max(shelf, bh)
        sheet_h = y + shelf
        canvas = [bytearray(sheet_w * 3) for _ in range(sheet_h)]
        moved = list(uvs)
        for b, px, py in placed:
            g, x0, y0, x1, y1 = b
            for r in range(y0, y1):
                canvas[py + r - y0][px * 3:(px + x1 - x0) * 3] = rows[r][x0 * 3:x1 * 3]
            for v in g:
                u, vv = uvs[2 * v], uvs[2 * v + 1]
                pxu = u * w - x0 + px                 # pixel column in the new sheet
                pyr = (1 - vv) * h - y0 + py          # pixel row from its top
                moved[2 * v] = pxu / sheet_w
                moved[2 * v + 1] = 1 - pyr / sheet_h
        write_png(os.path.join(out, part + ".png"), sheet_w, sheet_h, [bytes(r) for r in canvas])
        write_mesh(os.path.join(out, part + ".mesh"), verts, normals, moved, parts)
        print(f"{part}: {len(verts) // 3} verts, {len(placed)} patches, texture {sheet_w}x{sheet_h} from {w}x{h}")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
