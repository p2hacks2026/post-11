"""リボンとカバンの紐だけを作り直して、Unity 用 FBX を書き出す。
usage: blender -b <デザイナーの .blend> --python update_outfit.py -- <元の Nspire_Unity.blend> <元の Models フォルダ> <出力フォルダ>

デザイナーの .blend の「表情1」から胸のリボン (巫女_リボン_青 を使う部品) を読み、
元の Nspire_Unity.blend (体・カバン・フタ・骨) の古いリボンと紐だけを入れ替える。
(デザイナーの .blend には見本のカバン Cube.033 などがもう無いので、export_unity.py のかわりにこれを使う)
紐は、両端をカバンの横に付け、左肩にかけて「ぴんと張った糸」として通した平たい帯。
"""
import bpy, bmesh, sys, json, os, math
from mathutils import Vector
from mathutils.bvhtree import BVHTree
BASE, MODELS, OUT = sys.argv[sys.argv.index("--") + 1:][:3]
os.makedirs(OUT, exist_ok=True)
dims = json.load(open(os.path.join(MODELS, "dims.json")))
S = dims["scale"]
HALF_W, HALF_T = 0.0034, 0.0011           # 帯の幅・厚みの半分 (m)。見本の紐と同じくらい
GAP = 0.0016                              # 服とのすき間
HEAD_GAP = 0.0062                         # 頭を動かしても当たらないように、頭からは離す
SHOULDER = [Vector((0.0425, -0.004, 0.1675)), Vector((0.0435, 0.010, 0.1705)), Vector((0.0400, 0.024, 0.1675))]   # 見本の紐が左肩を越える所

# ---- デザイナーの .blend からリボンを読む ----
src = bpy.data.collections["nspire_表情1_まる目"]
dg = bpy.context.evaluated_depsgraph_get()
def ev(o):
    e = o.evaluated_get(dg); me = e.to_mesh()
    r = ([o.matrix_world @ v.co for v in me.vertices], [list(p.vertices) for p in me.polygons]); e.to_mesh_clear(); return r
byname = lambda n: [o for o in src.objects if o.type == 'MESH' and o.name.startswith(n)][0]
hv = ev(byname("巫女_頭"))[0]
P = Vector(((min(v.x for v in hv) + max(v.x for v in hv)) / 2, (min(v.y for v in hv) + max(v.y for v in hv)) / 2, min(v.z for v in ev(byname("巫女_胴体"))[0])))
ribbon = []
for o in src.objects:
    if o.type == 'MESH' and any(s.material and s.material.name.startswith("巫女_リボン_青") for s in o.material_slots):
        v, f = ev(o); ribbon.append(([(p - P) * S for p in v], f)); print("OUT ribbon", o.name, len(v))
assert ribbon

# ---- 元のモデルを開いて、古いリボンと紐を外す ----
bpy.ops.wm.open_mainfile(filepath=BASE)
body = bpy.data.objects["Nspire_Body"]; me = body.data
mi = {m.name: i for i, m in enumerate(me.materials)}
gi = {g.name: g.index for g in body.vertex_groups}
bm = bmesh.new(); bm.from_mesh(me); dl = bm.verts.layers.deform.active
def islands():
    seen = set()
    for v in bm.verts:
        if v in seen: continue
        st = [v]; seen.add(v); comp = []
        while st:
            a = st.pop(); comp.append(a)
            for e in a.link_edges:
                w = e.other_vert(a)
                if w not in seen: seen.add(w); st.append(w)
        fs = {f for a in comp for f in a.link_faces}
        yield comp, fs, me.materials[next(iter(fs)).material_index].name
part = {}; kill = []
for comp, fs, mat in list(islands()):
    flap = gi["BagFlap"] in comp[0][dl]
    if mat == "Nspire_Mark" or (mat == "Nspire_BagStrap" and not flap): kill += comp; continue
    ar = any(gi["Arm_R"] in v[dl] or gi["HandBall_R"] in v[dl] or any(k >= gi["SleeveSoft_R_0"] for k in v[dl].keys()) for v in comp)
    key = "lid" if flap else {"Nspire_BagBody": "bag", "Nspire_Clasp": "bag", "Nspire_Cloth": "robe", "Nspire_Sleeve": "sleeve", "Nspire_Trim": "sleeve"}.get(mat, "head" if gi["Head"] in comp[0][dl] else "torso" if gi["Tail_3"] in {k for v in comp for k in v[dl].keys()} else "hand")
    if key == "sleeve": key += "_R" if ar else "_L"
    ix = {v: i for i, v in enumerate(comp)}
    vs, ff = part.setdefault(key, ([], [])); off = len(vs)
    vs += [v.co.copy() for v in comp]; ff += [[off + ix[v] for v in f.verts] for f in fs]
print("OUT parts", {k: len(v[0]) for k, v in part.items()}, "removed", len(kill))
bmesh.ops.delete(bm, geom=kill, context='VERTS')
part["ribbon"] = ([], [])
for v, f in ribbon:
    off = len(part["ribbon"][0]); part["ribbon"][0].extend(v); part["ribbon"][1].extend([[off + i for i in q] for q in f])
T = {k: BVHTree.FromPolygons(*v) for k, v in part.items()}

# ---- 紐の通り道: 張った糸 (両端と肩は固定。短くなろうとし、服の面からは押し出される) ----
B = {k: Vector(v) for k, v in dims["bones"].items()}
ax = (B["BagFlapAxis"] - B["BagFlap"]).normalized(); bx = -ax          # カバンの横 (+ が体の内側 = 胸の側)
A_in, A_out = Vector(dims["strap_line"][0]), Vector(dims["strap_line"][-1])
if (A_in - A_out).dot(bx) < 0: bx = -bx
bf = (B["BagFront"] - B["BagMouth"]).normalized(); up = Vector((0, 0, 1)); C0 = B["BagMouth"]
half = max(abs((v - C0).dot(bx)) for v in part["lid"][0]) + HALF_T + 0.0012
bagp = lambda x, f, z: C0 + bx * x + bf * f + up * z
body_half = max(abs((v - C0).dot(bx)) for v in part["bag"][0])
print("OUT bag half", body_half, "lid+strap half", half)
# 横の面に沿って上がり、フタの外側を通って出る
IN = [bagp(body_half + 0.0002, 0.002, -0.013), bagp(half, 0.0005, -0.005)]
OUTE = [bagp(-half - 0.0012, -0.006, -0.001), bagp(-half, -0.003, -0.006), bagp(-body_half - 0.0002, -0.002, -0.013)]
BACK = [Vector((0.005, 0.040, 0.137)), Vector((-0.045, 0.034, 0.105)), Vector((-0.064, 0.010, 0.098))]
def lerp_path(ps, step):
    o = [ps[0]]
    for a, b in zip(ps, ps[1:]):
        n = max(1, round((b - a).length / step)); o += [a.lerp(b, k / n) for k in range(1, n + 1)]
    return o
ctrl = IN + SHOULDER + BACK + OUTE
ch = lerp_path(ctrl, 0.0025)
near = lambda q: min(range(len(ch)), key=lambda i: (ch[i] - q).length)
fix = set(range(near(IN[-1]) + 1)) | set(range(near(OUTE[0]), len(ch))) | {near(SHOULDER[1])}
def outn(key, co, nr):
    if key in ("sleeve_L", "sleeve_R"):      # 袖の軸から外へ
        a = B["Arm_" + key[-1]]; d = (B["Hand_" + key[-1]] - a).normalized(); r = (co - a) - d * (co - a).dot(d)
    elif key in ("robe", "torso", "ribbon"): r = Vector((co.x, co.y - 0.005, 0))
    else: return nr
    return -nr if nr.dot(r) < 0 else nr
def push(p, key, off):
    co, nr, i, d = T[key].find_nearest(p)
    if co is None or d > 0.02: return p
    nr = outn(key, co, nr); s = (p - co).dot(nr)
    return p + nr * (off - s) if s < off else p
TIP = max((v for v in part["ribbon"][0] if v.z < min(q.z for q in part["ribbon"][0]) + 0.004), key=lambda v: v.x - v.z)   # 右の足の先の角
DN = Vector((0.72, 0, -0.69))
for it in range(2500):
    new = ch[:]
    for i in range(1, len(ch) - 1):
        if i in fix: continue
        new[i] = (ch[i - 1] + ch[i + 1]) * 0.5
        for key, off in (("torso", HALF_T + GAP), ("robe", HALF_T + GAP), ("sleeve_L", HALF_T + GAP), ("sleeve_R", HALF_T + 0.0045), ("head", HEAD_GAP), ("lid", HALF_T + 0.002), ("bag", HALF_T + 0.001)):
            new[i] = push(new[i], key, off)
        # リボンの足の先にかぶらないように、右下へよける (正面から見た距離)
        q = new[i]; e = Vector((q.x - TIP.x, 0, q.z - TIP.z)); c = HALF_W + 0.0016
        if q.y < 0 and it < 400 and e.dot(DN) < c and abs(e.x) < 0.02: new[i] = q + DN * (c - e.dot(DN))     # まず足の先の下側へ回す
        elif q.y < 0 and e.length < c: new[i] = q + e.normalized() * (c - e.length)
    ch = new
# 角を丸める (曲がり目だけ少し)
for it in range(14):
    ch = [ch[0]] + [ch[i] * 0.5 + (ch[i - 1] + ch[i + 1]) * 0.25 for i in range(1, len(ch) - 1)] + [ch[-1]]

# 帯の面の向き: 体に沿う所は体の外向き、両端はカバンの横向き
nrm = []
for i, p in enumerate(ch):
    if i <= near(IN[1]) - 1: n = bx
    elif i >= near(OUTE[1]): n = -bx
    else:
        best = None
        for key in ("robe", "sleeve_L"):
            co, nr, _, d = T[key].find_nearest(p)
            if best is None or d < best[0]: best = (d, outn(key, co, nr))
        n = best[1]
    nrm.append(n.normalized())
for it in range(200):
    nrm = [nrm[0]] + [(nrm[i] * 2 + nrm[i - 1] + nrm[i + 1]).normalized() for i in range(1, len(nrm) - 1)] + [nrm[-1]]
N = 10; rings = []
mat_strap, mat_mark = mi["Nspire_BagStrap"], mi["Nspire_Mark"]
newp = {"strap": ([], [])}
def addv(co):
    v = bm.verts.new(co); v[dl][gi["Body"]] = 1.0; return v
def ring(i):
    p = ch[i]; t = (ch[min(i + 1, len(ch) - 1)] - ch[max(i - 1, 0)]).normalized()
    n = (nrm[i] - t * nrm[i].dot(t)).normalized(); w = t.cross(n); r = []
    for k in range(N):
        a = 2 * math.pi * (k + 0.5) / N; c, s = math.cos(a), math.sin(a)
        r.append(p + w * (HALF_W * math.copysign(abs(c) ** 0.45, c)) + n * (HALF_T * math.copysign(abs(s) ** 0.7, s)))
    return r
# 帯のふちが服に埋まる所は、帯ごと外へ押し出す
LID_W = max(abs((v - C0).dot(bx)) for v in part["lid"][0]) + 0.0007
LID_R = max(((v - B["BagFlap"]) - bx * (v - B["BagFlap"]).dot(bx)).length for v in part["lid"][0]) + 0.001
for it in range(12):
    sh = [Vector() for _ in ch]
    for i in range(len(ch)):
        if i <= 2 or i >= len(ch) - 3: continue
        for key in ("robe", "torso", "sleeve_L"):
            for c in ring(i):
                d = push(c, key, 0.0004) - c
                if d.length > sh[i].length: sh[i] = d
    # まわりもいっしょになだらかに動かす (そこだけふくらまないように)
        # 開くフタが通る所 (フタの幅の内側で、軸から届く範囲) には入らない
        if i > len(ch) // 2:
            for c in ring(i):
                h = c - B["BagFlap"]; side = -(c - C0).dot(bx); rad = (h - bx * h.dot(bx)).length
                if rad < LID_R and c.z > B["BagFlap"].z - 0.006 and side < LID_W:
                    d = -bx * (LID_W - side)
                    if d.length > sh[i].length: sh[i] = d
    sh = [max((sh[j] * math.exp(-((i - j) / 6) ** 2) for j in range(max(0, i - 14), min(len(ch), i + 15))), key=lambda d: d.length) * min(1, i / 4, (len(ch) - 1 - i) / 7) for i in range(len(ch))]
    ch = [p + d for p, d in zip(ch, sh)]
rings = [ring(i) for i in range(len(ch))]
vr = [[addv(c) for c in r] for r in rings]
fs = [bm.faces.new((vr[i][k], vr[i][(k + 1) % N], vr[i + 1][(k + 1) % N], vr[i + 1][k])) for i in range(len(vr) - 1) for k in range(N)]
fs += [bm.faces.new(vr[0][::-1]), bm.faces.new(vr[-1])]
for f in fs: f.material_index = mat_strap; f.smooth = True
for v, f in ribbon:
    vv = [addv(c) for c in v]; rf = []
    for q in f:
        nf = bm.faces.new([vv[i] for i in q]); nf.material_index = mat_mark; nf.smooth = len(v) > 20; rf.append(nf)   # 玉はなめらか、帯は角ばったまま
    bmesh.ops.recalc_face_normals(bm, faces=rf)
bmesh.ops.recalc_face_normals(bm, faces=fs)
# 当たりの確認
sv = [c for r in rings for c in r]
sf = [[i * N + k, i * N + (k + 1) % N, (i + 1) * N + (k + 1) % N, (i + 1) * N + k] for i in range(len(rings) - 1) for k in range(N)]
st = BVHTree.FromPolygons(sv, sf)
print("OUT sleeve_R at", sorted({a // N for a, _ in st.overlap(T["sleeve_R"])}), "robe at", sorted({a // N for a, _ in st.overlap(T["robe"])}), "torso", sorted({a // N for a, _ in st.overlap(T["torso"])}), "ends", near(IN[-1]), near(OUTE[0]), "shoulder", near(SHOULDER[1]))
print("OUT path", [tuple(round(x * 1000) for x in p) for p in ch[::6]])
print("OUT strap points", len(ch), "overlap", {k: len(st.overlap(t)) for k, t in T.items()})
from mathutils import Matrix
for ang in (30, 60, 90, 108, 112):
    best = []
    for sgn in (1, -1):
        M = Matrix.Translation(B["BagFlap"]) @ Matrix.Rotation(math.radians(ang * sgn), 4, ax) @ Matrix.Translation(-B["BagFlap"])
        best.append(len(st.overlap(BVHTree.FromPolygons([M @ v for v in part["lid"][0]], part["lid"][1]))))
    print("OUT lid open", ang, "(+,-)", best)
    M = Matrix.Translation(B["BagFlap"]) @ Matrix.Rotation(math.radians(ang), 4, ax) @ Matrix.Translation(-B["BagFlap"])
    hit = st.overlap(BVHTree.FromPolygons([M @ v for v in part["lid"][0]], part["lid"][1]))
    if hit: print("OUT   at", sorted({a // N for a, _ in hit}), "of", len(ch))
bm.to_mesh(me); bm.free(); me.update()

dec = [ch[0]]
for p in ch[1:]:
    if (p - dec[-1]).length >= 0.005: dec.append(p)
dec.append(ch[-1])
dims["strap_line"] = [list(p) for p in dec]; dims["strap_radius"] = 0.0026     # 袖の当たり判定用 (幅 3.4 と厚み 1.1 の間)
json.dump(dims, open(os.path.join(OUT, "dims.json"), "w"), indent=1)
keep = [bpy.data.objects[n] for n in ("NspireRig", "Nspire_Body", "Nspire_Eyes_Maru", "Nspire_Eyes_Nikkori", "Nspire_Eyes_Gyu")]
for o in bpy.context.view_layer.objects: o.select_set(o in keep)
bpy.context.view_layer.objects.active = keep[0]
bpy.ops.export_scene.fbx(filepath=os.path.join(OUT, "Nspire_Character.fbx"), use_selection=True, object_types={'ARMATURE', 'MESH'},
                         use_mesh_modifiers=True, add_leaf_bones=False, bake_anim=False, apply_scale_options='FBX_SCALE_UNITS',
                         axis_forward='-Z', axis_up='Y', mesh_smooth_type='FACE', use_armature_deform_only=True)
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT, "Nspire_Unity.blend"), copy=True)
print("OUT saved tris", sum(len(p.vertices) - 2 for p in me.polygons))
