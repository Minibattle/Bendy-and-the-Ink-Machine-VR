"""
Bakes vr-hand.zip (hand_final.fbx + gradient texture, recoloured) into the files the mod embeds:

    Resources/Hand/hands.bin   skinned mesh + skeleton for each hand, in Unity's coordinate system
    Resources/Hand/skin.bin    1024x1024 RGB texture, bottom row first, zlib compressed

Standard library only. Usage: python tools/convert_hand.py vr-hand.zip Resources/Hand
"""
import array
import io
import math
import struct
import sys
import zipfile
import zlib

FBX_NAME = "source/hand_final.fbx"
TEXTURE_NAME = "textures/lambert1_Base_Color_4.png"
TEXTURE_SIZE = 1024

# The supplied gradient is blue; the hands use the warm paper tones of the game's art instead.
GRADIENT_LIGHT = (150, 130, 88)   # fingertips
GRADIENT_DARK = (104, 86, 54)     # wrist
GRADIENT_ALPHA_RANGE = (90, 255)   # the texture stores its smooth gradient in the alpha channel
EDGE_ERODE = 2                     # anti-aliased pixels dropped from each UV island edge (they read darker)


# ---------------------------------------------------------------- binary FBX

class Node:
    __slots__ = ("name", "props", "kids")

    def __init__(self, name, props, kids):
        self.name, self.props, self.kids = name, props, kids

    def find(self, name):
        return next((k for k in self.kids if k.name == name), None)

    def all(self, name):
        return [k for k in self.kids if k.name == name]


def read_prop(d, o):
    t = chr(d[o]); o += 1
    scalars = {"Y": ("<h", 2), "C": ("<B", 1), "I": ("<i", 4), "F": ("<f", 4), "D": ("<d", 8), "L": ("<q", 8)}
    if t in scalars:
        f, n = scalars[t]
        return struct.unpack_from(f, d, o)[0], o + n
    if t in "fdlib":
        count, enc, clen = struct.unpack_from("<III", d, o); o += 12
        raw = d[o:o + clen]; o += clen
        if enc == 1:
            raw = zlib.decompress(raw)
        a = array.array({"f": "f", "d": "d", "l": "q", "i": "i", "b": "b"}[t])
        a.frombytes(raw[:count * a.itemsize])
        return a, o
    if t in "SR":
        n = struct.unpack_from("<I", d, o)[0]; o += 4
        v = bytes(d[o:o + n]); o += n
        return (v.decode("utf-8", "replace") if t == "S" else v), o
    raise ValueError("unknown FBX property type " + t)


def read_node(d, o, ver):
    if ver >= 7500:
        end, nprops, _ = struct.unpack_from("<QQQ", d, o); o += 24
    else:
        end, nprops, _ = struct.unpack_from("<III", d, o); o += 12
    nlen = d[o]; o += 1
    if end == 0:
        return None, o
    name = d[o:o + nlen].decode(); o += nlen
    props = []
    for _ in range(nprops):
        v, o = read_prop(d, o)
        props.append(v)
    kids = []
    sentinel = 25 if ver >= 7500 else 13
    while o < end:
        if end - o == sentinel and not any(d[o:end]):
            break
        k, o = read_node(d, o, ver)
        if k is None:
            break
        kids.append(k)
    return Node(name, props, kids), end


def load_fbx(d):
    if not d.startswith(b"Kaydara FBX Binary"):
        raise SystemExit("not a binary FBX")
    ver = struct.unpack_from("<I", d, 23)[0]
    o, roots = 27, []
    while o < len(d):
        n, o = read_node(d, o, ver)
        if n is None:
            break
        roots.append(n)
    return Node("root", [], roots)


def short(n):
    return n.props[1].split("\x00")[0]


# ---------------------------------------------------------------- matrices (row-major lists of 16)

def from_fbx(a):
    """FBX stores column-major with translation in elements 12-14."""
    return [a[0], a[4], a[8], a[12], a[1], a[5], a[9], a[13], a[2], a[6], a[10], a[14], a[3], a[7], a[11], a[15]]


def mul(a, b):
    return [sum(a[r * 4 + k] * b[k * 4 + c] for k in range(4)) for r in range(4) for c in range(4)]


def point(m, p):
    return [m[r * 4] * p[0] + m[r * 4 + 1] * p[1] + m[r * 4 + 2] * p[2] + m[r * 4 + 3] for r in range(3)]


def direction(m, v):
    return [m[r * 4] * v[0] + m[r * 4 + 1] * v[1] + m[r * 4 + 2] * v[2] for r in range(3)]


def det3(m):
    return (m[0] * (m[5] * m[10] - m[6] * m[9]) - m[1] * (m[4] * m[10] - m[6] * m[8]) + m[2] * (m[4] * m[9] - m[5] * m[8]))


def inverse(m):
    """General 4x4 inverse by Gauss-Jordan."""
    a = [list(m[r * 4:r * 4 + 4]) + [1.0 if r == c else 0.0 for c in range(4)] for r in range(4)]
    for c in range(4):
        p = max(range(c, 4), key=lambda r: abs(a[r][c]))
        a[c], a[p] = a[p], a[c]
        d = a[c][c]
        a[c] = [v / d for v in a[c]]
        for r in range(4):
            if r != c:
                f = a[r][c]
                a[r] = [x - f * y for x, y in zip(a[r], a[c])]
    return [a[r][c + 4] for r in range(4) for c in range(4)]


MIRROR = [-1.0, 0, 0, 0, 0, 1.0, 0, 0, 0, 0, 1.0, 0, 0, 0, 0, 1.0]


def to_unity(m):
    """Right-handed FBX to left-handed Unity, mirroring X as Unity's own importer does."""
    return mul(mul(MIRROR, m), MIRROR)


def decompose(m):
    """Position, rotation quaternion (x, y, z, w) and uniform scale of a rigid-plus-scale matrix."""
    sx = math.sqrt(m[0] ** 2 + m[4] ** 2 + m[8] ** 2)
    sy = math.sqrt(m[1] ** 2 + m[5] ** 2 + m[9] ** 2)
    sz = math.sqrt(m[2] ** 2 + m[6] ** 2 + m[10] ** 2)
    r = [m[0] / sx, m[1] / sy, m[2] / sz, m[4] / sx, m[5] / sy, m[6] / sz, m[8] / sx, m[9] / sy, m[10] / sz]
    t = r[0] + r[4] + r[8]
    if t > 0:
        s = math.sqrt(t + 1) * 2
        q = [(r[7] - r[5]) / s, (r[2] - r[6]) / s, (r[3] - r[1]) / s, s / 4]
    elif r[0] > r[4] and r[0] > r[8]:
        s = math.sqrt(1 + r[0] - r[4] - r[8]) * 2
        q = [s / 4, (r[1] + r[3]) / s, (r[2] + r[6]) / s, (r[7] - r[5]) / s]
    elif r[4] > r[8]:
        s = math.sqrt(1 + r[4] - r[0] - r[8]) * 2
        q = [(r[1] + r[3]) / s, s / 4, (r[5] + r[7]) / s, (r[2] - r[6]) / s]
    else:
        s = math.sqrt(1 + r[8] - r[0] - r[4]) * 2
        q = [(r[2] + r[6]) / s, (r[5] + r[7]) / s, s / 4, (r[3] - r[1]) / s]
    return [m[3], m[7], m[11]], q, (sx, sy, sz)


# ---------------------------------------------------------------- scene

def prop70(model, name, default):
    p70 = model.find("Properties70")
    for p in p70.all("P") if p70 else []:
        if p.props[0] == name:
            return [float(v) for v in p.props[-3:]]
    return default


def build_hand(mesh_model, objects, parents, children):
    geom = next(objects[c] for c in children[mesh_model.props[0]] if objects[c].name == "Geometry")
    skin = next(objects[c] for c in children[geom.props[0]] if objects[c].name == "Deformer")
    clusters = [objects[c] for c in children[skin.props[0]] if objects[c].name == "Deformer"]

    links, mesh_bind = {}, None
    for cl in clusters:
        joint = next(objects[c] for c in children[cl.props[0]] if objects[c].name == "Model")
        links[joint.props[0]] = (cl, from_fbx(cl.find("TransformLink").props[0]))
        mesh_bind = from_fbx(cl.find("Transform").props[0])
        # Transform maps mesh space into the space of the bind pose as seen from the link.
    any_cluster = clusters[0]
    link0 = from_fbx(any_cluster.find("TransformLink").props[0])
    mesh_world = mul(link0, from_fbx(any_cluster.find("Transform").props[0]))

    # The whole joint tree this skin belongs to.
    start = next(iter(links))
    top = start
    while parents.get(top) in objects and objects[parents[top]].name == "Model" and objects[parents[top]].props[2] == "LimbNode":
        top = parents[top]
    order, stack = [], [(top, -1)]
    while stack:
        jid, parent = stack.pop()
        index = len(order)
        order.append((jid, parent))
        for c in reversed(children.get(jid, [])):
            if c in objects and objects[c].name == "Model" and objects[c].props[2] == "LimbNode":
                stack.append((c, index))

    # Bind pose in FBX space; joints without a cluster hang off their parent by their local offset.
    world = {}
    for jid, parent in order:
        if jid in links:
            world[jid] = links[jid][1]
        elif parent >= 0:
            t = prop70(objects[jid], "Lcl Translation", [0, 0, 0])
            offset = [1.0, 0, 0, t[0], 0, 1.0, 0, t[1], 0, 0, 1.0, t[2], 0, 0, 0, 1.0]
            world[jid] = mul(world[order[parent][0]], offset)
        else:
            first = next(j for j, _ in order if j in links)
            world[jid] = links[first][1]

    bones = []
    index_of = {}
    for jid, parent in order:
        index_of[jid] = len(bones)
        uw = to_unity(world[jid])
        local = mul(inverse(to_unity(world[order[parent][0]])), uw) if parent >= 0 else uw
        pos, rot, scale = decompose(local)
        bones.append(dict(name=short(objects[jid]), parent=parent, pos=pos, rot=rot, scale=scale, world=uw,
                          bind=inverse(uw), skinned=jid in links))

    # Weights per control point.
    influences = {}
    for jid, (cl, _) in links.items():
        idx, wts = cl.find("Indexes"), cl.find("Weights")
        if idx is None:
            continue
        for v, w in zip(idx.props[0], wts.props[0]):
            influences.setdefault(v, []).append((w, index_of[jid]))

    src_v = geom.find("Vertices").props[0]
    src_n = geom.find("LayerElementNormal").find("Normals").props[0]
    uv_layer = geom.find("LayerElementUV")
    src_uv, uv_index = uv_layer.find("UV").props[0], uv_layer.find("UVIndex").props[0]
    polygons = geom.find("PolygonVertexIndex").props[0]
    normal_mode = geom.find("LayerElementNormal").find("MappingInformationType").props[0]

    um = to_unity(mesh_world)
    vertices, remap, triangles, poly, corner = [], {}, [], [], 0

    def vertex(cp, pv):
        key = (cp, uv_index[pv])
        if key in remap:
            return remap[key]
        n_i = pv if normal_mode == "ByPolygonVertex" else cp
        p = point(um, [-src_v[cp * 3], src_v[cp * 3 + 1], src_v[cp * 3 + 2]])
        n = direction(um, [-src_n[n_i * 3], src_n[n_i * 3 + 1], src_n[n_i * 3 + 2]])
        length = math.sqrt(sum(c * c for c in n)) or 1.0
        inf = sorted(influences.get(cp, [(1.0, 0)]), reverse=True)[:4]
        total = sum(w for w, _ in inf) or 1.0
        inf = [(w / total, b) for w, b in inf] + [(0.0, 0)] * (4 - len(inf))
        remap[key] = len(vertices)
        vertices.append((p, [c / length for c in n], (src_uv[uv_index[pv] * 2], src_uv[uv_index[pv] * 2 + 1]), inf))
        return remap[key]

    for i, value in enumerate(polygons):
        last = value < 0
        poly.append((~value if last else value, i))
        if last:
            for k in range(1, len(poly) - 1):
                # Mirroring X flips the winding, so the order is reversed here.
                a, b, c = poly[0], poly[k + 1], poly[k]
                triangles += [vertex(*a), vertex(*b), vertex(*c)]
            poly = []

    return dict(name=short(mesh_model), bones=bones, vertices=vertices, triangles=triangles,
                mirrored=det3(to_unity(mesh_world)) < 0, unskinned=[b["name"] for b in bones if not b["skinned"]])


def pack_hand(h):
    out = io.BytesIO()
    def w(fmt, *v): out.write(struct.pack("<" + fmt, *v))
    w("i", len(h["bones"]))
    for b in h["bones"]:
        name = b["name"].encode()
        w("i", len(name)); out.write(name)
        w("i", b["parent"])
        w("3f", *b["pos"]); w("4f", *b["rot"]); w("16f", *b["bind"])
    w("i", len(h["vertices"]))
    for p, n, uv, inf in h["vertices"]:
        w("3f", *p); w("3f", *n); w("2f", *uv)
        w("4i", *[b for _, b in inf]); w("4f", *[x for x, _ in inf])
    w("i", len(h["triangles"]))
    w(f"{len(h['triangles'])}i", *h["triangles"])
    return out.getvalue()


# ---------------------------------------------------------------- texture

def decode_png(d):
    w, h, depth, ctype = struct.unpack(">IIBB", d[16:26])
    if depth != 8 or ctype not in (2, 6):
        raise SystemExit("unsupported PNG format")
    bpp = 3 if ctype == 2 else 4
    o, idat = 8, bytearray()
    while o < len(d):
        n, t = struct.unpack(">I4s", d[o:o + 8])
        if t == b"IDAT":
            idat += d[o + 8:o + 8 + n]
        o += 12 + n
    raw = zlib.decompress(bytes(idat))
    stride = w * bpp
    prev = bytearray(stride)
    rows = []
    for y in range(h):
        f = raw[y * (stride + 1)]
        row = bytearray(raw[y * (stride + 1) + 1:(y + 1) * (stride + 1)])
        if f == 1:
            for i in range(bpp, stride): row[i] = (row[i] + row[i - bpp]) & 255
        elif f == 2:
            for i in range(stride): row[i] = (row[i] + prev[i]) & 255
        elif f == 3:
            for i in range(stride):
                row[i] = (row[i] + (((row[i - bpp] if i >= bpp else 0) + prev[i]) >> 1)) & 255
        elif f == 4:
            for i in range(stride):
                a = row[i - bpp] if i >= bpp else 0
                b, c = prev[i], prev[i - bpp] if i >= bpp else 0
                p = a + b - c
                pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                row[i] = (row[i] + (a if pa <= pb and pa <= pc else b if pb <= pc else c)) & 255
        rows.append(row)
        prev = row
    return w, h, bpp, rows


def pull_push(shade, size):
    """Fills every pixel marked -1 with a smooth blend of the real pixels around it."""
    levels = [(shade, size)]
    cur, n = shade, size
    while n > 1:                                     # pull: average the real pixels of each 2x2 block
        m = n // 2
        nxt = [-1.0] * (m * m)
        for y in range(m):
            for x in range(m):
                t = c = 0.0
                for dy in (0, 1):
                    row = (2 * y + dy) * n
                    for dx in (0, 1):
                        v = cur[row + 2 * x + dx]
                        if v >= 0: t += v; c += 1
                if c: nxt[y * m + x] = t / c
        levels.append((nxt, m))
        cur, n = nxt, m
    for k in range(len(levels) - 2, -1, -1):         # push: gaps take the coarser grid's value, sampled bilinearly
        fine, n = levels[k]
        coarse, m = levels[k + 1]
        fine = fine[:]
        for y in range(n):
            cy = min(max((y + 0.5) / 2 - 0.5, 0.0), m - 1.0)
            y0 = int(cy); y1 = min(y0 + 1, m - 1); fy = cy - y0
            for x in range(n):
                i = y * n + x
                if fine[i] >= 0: continue
                cx = min(max((x + 0.5) / 2 - 0.5, 0.0), m - 1.0)
                x0 = int(cx); x1 = min(x0 + 1, m - 1); fx = cx - x0
                a = coarse[y0 * m + x0]; b = coarse[y0 * m + x1]; c = coarse[y1 * m + x0]; e = coarse[y1 * m + x1]
                fine[i] = (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + e * fx) * fy
        levels[k] = (fine, n)
    return levels[0][0]


def bake_texture(d, size):
    w, h, bpp, rows = decode_png(d)
    if bpp != 4:
        raise SystemExit("the gradient texture needs an alpha channel")
    step = w // size
    low, high = GRADIENT_ALPHA_RANGE

    # Shade (0-1) per pixel from alpha; -1 marks empty space between UV islands.
    shade = [-1.0] * (size * size)
    frontier = []
    for y in range(size):
        band = rows[y * step:(y + 1) * step]
        for x in range(size):
            values = [r[(x * step + s) * 4 + 3] for r in band for s in range(step)]
            values = [v for v in values if v >= 16]
            if values:
                shade[y * size + x] = max(0.0, min(1.0, (sum(values) / len(values) - low) / (high - low)))
                frontier.append(y * size + x)

    # The islands' outermost pixels are only partly covered (anti-aliased), so their alpha reads as a darker shade: a
    # dark rim along every UV seam, seen as lines on the hands. They are dropped and refilled from inside the island.
    for _ in range(EDGE_ERODE):
        rim = [i for i in range(size * size) if shade[i] >= 0 and any(
            not (0 <= ny < size and 0 <= nx < size) or shade[ny * size + nx] < 0
            for ny, nx in ((i // size - 1, i % size), (i // size + 1, i % size), (i // size, i % size - 1), (i // size, i % size + 1)))]
        for i in rim: shade[i] = -1.0

    # The "empty" space between the islands is not all unused: about a tenth of the hand's triangles sample it. It is
    # filled smoothly from the islands around it (pull-push: averages over ever coarser grids, then each gap takes the
    # blended value of the grid above), never copied outward in straight runs, which drew streaks on the hands.
    shade = pull_push(shade, size)

    # Specks: a pixel much darker than the ones around it (a partly covered pixel by a small hole) takes their median.
    fixed = shade[:]
    for y in range(1, size - 1):
        for x in range(1, size - 1):
            around = sorted(shade[(y + dy) * size + x + dx] for dy in (-1, 0, 1) for dx in (-1, 0, 1))
            if shade[y * size + x] < around[4] - 0.08: fixed[y * size + x] = around[4]
    shade = fixed

    out = bytearray(size * size * 3)
    o = 0
    for y in range(size - 1, -1, -1):  # Unity textures start at the bottom row
        for x in range(size):
            t = max(0.0, shade[y * size + x])
            for c in range(3):
                out[o] = int(GRADIENT_DARK[c] + (GRADIENT_LIGHT[c] - GRADIENT_DARK[c]) * t + 0.5)
                o += 1
    return zlib.compress(bytes(out), 9)


# ---------------------------------------------------------------- main

def main(zip_path, out_dir):
    z = zipfile.ZipFile(zip_path)
    root = load_fbx(z.read(FBX_NAME))
    objects = {k.props[0]: k for k in root.find("Objects").kids if k.props and isinstance(k.props[0], int)}
    parents, children = {}, {}
    for c in root.find("Connections").all("C"):
        if c.props[0] == "OO":
            parents[c.props[1]] = c.props[2]
            children.setdefault(c.props[2], []).append(c.props[1])

    meshes = [m for m in root.find("Objects").all("Model") if m.props[2] == "Mesh"]
    # The FBX holds two identical copies of the right hand; the mod mirrors one for the left.
    hands = [build_hand(meshes[0], objects, parents, children)]

    for h in hands:
        xs = [v[0][0] for v in h["vertices"]]; ys = [v[0][1] for v in h["vertices"]]; zs = [v[0][2] for v in h["vertices"]]
        print(f"{h['name']}: {len(h['bones'])} bones, {len(h['vertices'])} verts, {len(h['triangles']) // 3} tris, "
              f"bounds x {min(xs):.2f}..{max(xs):.2f} y {min(ys):.2f}..{max(ys):.2f} z {min(zs):.2f}..{max(zs):.2f}, "
              f"mirrored transform: {h['mirrored']}, joints without skin: {h['unskinned']}")
        for b in h["bones"]:
            p = b["world"]
            print(f"   {b['name']:<24} parent {b['parent']:>3}  world ({p[3]:6.2f} {p[7]:6.2f} {p[11]:6.2f})  scale {b['scale'][0]:.2f} {b['scale'][1]:.2f} {b['scale'][2]:.2f}")

    import os
    os.makedirs(out_dir, exist_ok=True)
    with open(os.path.join(out_dir, "hands.bin"), "wb") as f:
        f.write(b"BVH1" + struct.pack("<i", len(hands)))
        for h in hands:
            blob = pack_hand(h)
            name = h["name"].encode()
            f.write(struct.pack("<i", len(name)) + name + struct.pack("<i", len(blob)) + blob)
    with open(os.path.join(out_dir, "skin.bin"), "wb") as f:
        f.write(struct.pack("<i", TEXTURE_SIZE) + bake_texture(z.read(TEXTURE_NAME), TEXTURE_SIZE))
    for n in ("hands.bin", "skin.bin"):
        print(n, os.path.getsize(os.path.join(out_dir, n)), "bytes")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
