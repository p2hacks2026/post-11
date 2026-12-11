import math
"""!nspire キャラを Unity 用 FBX に書き出す。
usage: blender -b <src.blend> --python export_unity.py -- <out_dir> <out_blend>
- 表情1 の体 + 3種類の目 (まる目/にっこり/ぎゅっ) を1体にまとめる
- 全モディファイアを適用、実寸 (耳の先〜しっぽの先 = 0.25 m)
- しっぽに骨 3 本 (Tail_1..3)、他は Body 骨に 100%
- 床のフタ (Cube.029) を別 FBX に (ヒンジ = 奥の辺)
"""
import bpy, bmesh, sys, json, os
from mathutils import Vector, Matrix
argv = sys.argv[sys.argv.index("--") + 1:]
OUT_DIR, OUT_BLEND = argv[0], argv[1]
HEIGHT_M = 0.25
os.makedirs(OUT_DIR, exist_ok=True)

C = [bpy.data.collections[n] for n in ("nspire_表情1_まる目", "nspire_表情2_にっこり", "nspire_表情3_ぎゅっ")]
def stem(n): return n.split('.')[0]
def in_col(c, pred): return [o for o in c.objects if o.type == 'MESH' and pred(o)]
EYES = {
    "Maru":    (0, lambda o: stem(o.name) in ("巫女_目_ふち", "巫女_目_白")),
    "Nikkori": (1, lambda o: o.name == "Cube.019"),
    "Gyu":     (2, lambda o: o.name in ("Cube.024", "Cube.025")),
}
head = [in_col(c, lambda o: stem(o.name) == "巫女_頭")[0] for c in C]

# ---- 新しいカバン (表情2 に付けたもの) を表情1 に付け、ストラップを体に沿わせて作る ----
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import newbag
ROOT1 = bpy.data.objects["nspire_表情1_まる目_Root"]
NB = newbag.assemble(C[0], ROOT1)
NB_STRAP, STRAP_CHAIN = newbag.build_strap(C[0], NB, ROOT1)
dg = bpy.context.evaluated_depsgraph_get()

def world_bm(o):
    e = o.evaluated_get(dg)
    me = e.to_mesh()
    bm = bmesh.new(); bm.from_mesh(me)
    bm.transform(e.matrix_world)
    mats = [s.material for s in o.material_slots]
    e.to_mesh_clear()
    return bm, mats

# ---- ピボット: 頭の中心 (x,y)、しっぽの先 (z) ----
hb = [head[0].matrix_world @ Vector(c) for c in head[0].bound_box]
hb = [Vector(v) for v in hb]
e = head[0].evaluated_get(dg); me = e.to_mesh(); hv = [e.matrix_world @ v.co for v in me.vertices]; e.to_mesh_clear()
PX = (min(v.x for v in hv) + max(v.x for v in hv)) / 2
PY = (min(v.y for v in hv) + max(v.y for v in hv)) / 2
body_objs = [o for o in C[0].objects if o.type == 'MESH'
             and not EYES["Maru"][1](o)
             and not o.name.startswith("バッグ_")                                # 古いカバンは使わない
             and not (not o.material_slots and not o.modifiers)]          # 中身のない補助ボックスは除く
allz = []
for o in body_objs:
    e = o.evaluated_get(dg); me = e.to_mesh(); allz += [(e.matrix_world @ v.co).z for v in me.vertices]; e.to_mesh_clear()
ZMIN, ZMAX = min(allz), max(allz)
S = HEIGHT_M / (ZMAX - ZMIN)
print("EXP pivot", PX, PY, ZMIN, "height", ZMAX - ZMIN, "scale", S)
def to_local(bm, extra=Vector()):
    bm.transform(Matrix.Scale(S, 4) @ Matrix.Translation(-Vector((PX, PY, ZMIN)) + extra))

# ---- しっぽの範囲: スカートのすそより下の胴体 ----
skirt = in_col(C[0], lambda o: stem(o.name) == "巫女_身ごろ_スカート")[0]
e = skirt.evaluated_get(dg); me = e.to_mesh(); HEM = min((e.matrix_world @ v.co).z for v in me.vertices); e.to_mesh_clear()
T_TOP = (HEM + 0.15 - ZMIN) * S            # しっぽの付け根 (ローカル, m)
T_TIP = 0.0
print("EXP tail", T_TOP, "m")
BONES = ["Body", "Tail_1", "Tail_2", "Tail_3", "Arm_L", "Arm_R", "Hand_L", "Hand_R", "BagFlap", "BagMouth", "BagFlapAxis", "Head", "HandBall_L", "HandBall_R", "BagFront"] + [f"SleeveSoft_R_{k}" for k in range(16)]

# ---- カバン: フタ (BagFlap, 軸は新しいカバンの奥の辺) / 口 (BagMouth) / 軸の向きの目印 (BagFlapAxis) ----
def bag_local(w):
    return (w - Vector((PX, PY, ZMIN))) * S
FLAP_HINGE = bag_local(NB["hinge_world"])
FLAP_AXIS = NB["hinge_axis_world"].normalized()                 # この軸まわりに +84° でフタが開く (Blender)
BAG_MOUTH = bag_local(NB["body_matrix"] @ Vector((0.0, 0.0, 0.98)))
BAG_FRONT = (NB["body_matrix"].to_3x3() @ Vector((0.0, -1.0, 0.0))).normalized()
def is_flap(o):
    return o.name == "NewBag_Lid"
# 手の玉の中心 (左右)
_ho = [o for o in C[0].objects if o.name == "Cube.011"][0]
_e = _ho.evaluated_get(dg); _m = _e.to_mesh(); _hv = [bag_local(_ho.matrix_world @ v.co) for v in _m.vertices]; _e.to_mesh_clear()
BALL = {}
for side in (1, -1):
    vs = [v for v in _hv if v.x * side > 0]
    BALL[side] = Vector([(min(v[i] for v in vs) + max(v[i] for v in vs)) / 2 for i in range(3)])
print("EXP ball", BALL)

# ---- 頭 (Head): 首の付け根を中心に回す。頭・耳・目・口など、首より上の部品 ----
NECK = bag_local(Vector((PX, PY, 8.72)))
def is_head(o):
    bbw = [o.matrix_world @ Vector(c) for c in o.bound_box]
    return sum(v.z for v in bbw) / 8 > 8.75

# ---- 腕 (袖 + 手): 肩の軸 (元の巫女風キャラの腕の軸) ----
ARM_P = Vector((1.071, 0.0, 2.283)); ARM_D = Vector((0.867, 0.0, -0.498)).normalized()
R0 = [o for o in C[0].objects if o.type == 'EMPTY'][0].matrix_world.translation
def arm_local(side, s_):
    p = ARM_P + ARM_D * s_
    w = R0 + Vector((p.x * side, p.y, p.z))
    return (w - Vector((PX, PY, ZMIN))) * S
SH = {1: arm_local(1, -0.32), -1: arm_local(-1, -0.32)}        # 回転の中心 (肩)
SLEEVE0 = {1: arm_local(1, -0.42), -1: arm_local(-1, -0.42)}   # 袖の付け根
DIRL = {1: (arm_local(1, 0.5) - arm_local(1, -0.5)).normalized(), -1: (arm_local(-1, 0.5) - arm_local(-1, -0.5)).normalized()}
WRIST = {1: arm_local(1, 0.70), -1: arm_local(-1, 0.70)}        # 手首 (手の回転の中心)
def is_arm(o):
    return stem(o.name).startswith("巫女_袖") or o.name == "Cube.011"
def is_hand(o):
    return o.name == "Cube.011"                                    # 袖から出ている丸い手 (左右ミラー)
def arm_weights(co):
    side = 1 if co.x > 0 else -1
    sv = (co - SLEEVE0[side]).dot(DIRL[side])
    t = min(max(sv / 0.014, 0.0), 1.0); t = t * t * (3 - 2 * t)
    b = "Arm_L" if side > 0 else "Arm_R"
    w = {"Body": 1 - t, b: t} if t < 1 else {b: 1.0}
    if side < 0:
        # 右の袖: 袖の中ほどと袖口の 2 つの輪 (各 8 本の柔らかい骨) へ少しずつ受け渡す。
        # カバン・フタ・ベルトに触れたとき、ここが押されて袖が曲がる
        s_ = (co - SH[-1]).dot(DIRL[-1])
        r = (co - SH[-1]) - DIRL[-1] * s_
        ang = math.atan2(r.dot(SOFT_E2), r.dot(SOFT_E1)) % (2 * math.pi)
        f = ang / (2 * math.pi / SOFT_N); i0 = int(f) % SOFT_N; i1 = (i0 + 1) % SOFT_N; a = f - int(f)
        def ring(k, amount):
            return {f"SleeveSoft_R_{k * SOFT_N + i0}": amount * (1 - a), f"SleeveSoft_R_{k * SOFT_N + i1}": amount * a}
        sm = lambda x: x * x * (3 - 2 * x)
        wa = w[b]
        if s_ > SOFT_S[0]:
            if s_ < SOFT_S[1]:
                t = sm((s_ - SOFT_S[0]) / (SOFT_S[1] - SOFT_S[0])); w[b] = wa * (1 - t); parts = ring(0, wa * t)
            elif s_ < SOFT_S[2]:
                t = sm((s_ - SOFT_S[1]) / (SOFT_S[2] - SOFT_S[1])); w[b] = 0.0; parts = ring(0, wa * (1 - t)); parts.update({k: parts.get(k, 0) + v for k, v in ring(1, wa * t).items()})
            else:
                w[b] = 0.0; parts = ring(1, wa)
            for k, v in parts.items(): w[k] = w.get(k, 0) + v
            w = {k: v for k, v in w.items() if v > 1e-4}
    return w
SOFT_S = (0.004, 0.030, 0.054)    # 柔らかくなり始める位置 / 袖の中ほどの輪 / 袖口の輪 (肩からの距離, m)
SOFT_N = 8                         # 輪ごとの骨の数
SOFT_RAD = (0.022, 0.028)
_up = Vector((0, 0, 1))
SOFT_E1 = (_up - DIRL[-1] * _up.dot(DIRL[-1])).normalized()   # 袖の上
SOFT_E2 = DIRL[-1].cross(SOFT_E1)
def soft_pos(k):
    ri, j = divmod(k, SOFT_N)
    a = 2 * math.pi * j / SOFT_N
    return SH[-1] + DIRL[-1] * SOFT_S[ri + 1] + (SOFT_E1 * math.cos(a) + SOFT_E2 * math.sin(a)) * SOFT_RAD[ri]
def tail_weights(z):
    t = (T_TOP - z) / (T_TOP - T_TIP)       # 0 = 付け根, 1 = 先
    nodes = [0.0, 1 / 3, 2 / 3, 1.0]
    if t <= 0: return {"Body": 1.0}
    for k in range(3):
        if t <= nodes[k + 1]:
            f = (t - nodes[k]) / (nodes[k + 1] - nodes[k])
            return {BONES[k]: 1 - f, BONES[k + 1]: f}
    return {"Tail_3": 1.0}

# ---- 新しいシーンを作って組み立て ----
out = bpy.data.scenes.new("NspireExport")
bpy.context.window.scene = out if bpy.context.window else None
col = out.collection
MATNAME = {"Material": "Nspire_Skin", "Material.001": "Nspire_Line", "Material.002": "Nspire_EyeWhite",
           "Material.005": "Nspire_Trim", "Material.011": "Nspire_Mouth", "バッグ_ベルト": "Nspire_BagStrap",
           "バッグ_深緑": "Nspire_BagBody", "巫女_リボン_青": "Nspire_Mark", "巫女_リボン_青.001": "Nspire_MarkLight",
           "巫女_布_オレンジ": "Nspire_Cloth", "巫女_布_白": "Nspire_Sleeve", "金具_真鍮": "Nspire_Clasp"}
SKIN = bpy.data.materials["Material"]

def build(name, objs, offset=Vector(), weights_for=None, head_all=False):
    big = bmesh.new(); mats = []
    dl = big.verts.layers.deform.verify()
    for o in objs:
        bm, ms = world_bm(o)
        ms = [m or SKIN for m in ms] or [SKIN]
        to_local(bm, offset)
        idx = []
        for m in ms:
            if m not in mats: mats.append(m)
            idx.append(mats.index(m))
        if not bm.faces: bm.free(); continue
        vmap = {}
        for v in bm.verts:
            nv = big.verts.new(v.co); vmap[v] = nv
            if head_all or is_head(o):
                w = {"Head": 1.0}
            elif weights_for and weights_for(o):
                w = tail_weights(v.co.z)
            elif weights_for and is_flap(o):
                w = {"BagFlap": 1.0}
            elif weights_for and is_hand(o):
                w = {"HandBall_L" if v.co.x > 0 else "HandBall_R": 1.0}
            elif weights_for and is_arm(o):
                w = arm_weights(v.co)
            else:
                w = {"Body": 1.0}
            for b, val in w.items():
                nv[dl][BONES.index(b)] = val
        for f in bm.faces:
            try:
                nf = big.faces.new([vmap[v] for v in f.verts]); nf.material_index = idx[min(f.material_index, len(idx) - 1)]; nf.smooth = f.smooth
            except ValueError:
                pass
        bm.free()
    me = bpy.data.meshes.new(name); big.to_mesh(me); big.free()
    for m in mats:
        me.materials.append(m)
    ob = bpy.data.objects.new(name, me); col.objects.link(ob)
    for b in BONES: ob.vertex_groups.new(name=b)
    for p in me.polygons: p.use_smooth = True
    return ob

body = build("Nspire_Body", body_objs, weights_for=lambda o: stem(o.name) == "巫女_胴体")
eyes = []
for key, (ci, pred) in EYES.items():
    objs = in_col(C[ci], pred)
    off = (head[0].matrix_world.translation - head[ci].matrix_world.translation)
    eyes.append(build("Nspire_Eyes_" + key, objs, offset=off, head_all=True))

# ---- アーマチュア ----
arm_d = bpy.data.armatures.new("NspireRig"); rig = bpy.data.objects.new("NspireRig", arm_d); col.objects.link(rig)
bpy.context.view_layer.objects.active = rig
for w in (bpy.context.window,):
    pass
with bpy.context.temp_override(scene=out, view_layer=out.view_layers[0], active_object=rig, object=rig, selected_objects=[rig]):
    bpy.ops.object.mode_set(mode='EDIT')
    eb = arm_d.edit_bones
    b0 = eb.new("Body"); b0.head = (0, 0, T_TOP); b0.tail = (0, 0, T_TOP + 0.06)
    prev = b0
    zs = [T_TOP, T_TOP * 2 / 3, T_TOP / 3, 0.0]
    for k in range(3):
        b = eb.new(f"Tail_{k+1}"); b.head = (0, 0, zs[k]); b.tail = (0, 0, zs[k + 1]); b.parent = prev; b.use_connect = (k > 0); prev = b
    for side, nm in ((1, "Arm_L"), (-1, "Arm_R")):
        b = eb.new(nm); b.head = SH[side]; b.tail = SH[side] + DIRL[side] * 0.04; b.parent = b0
        hb = eb.new(nm.replace("Arm", "Hand")); hb.head = WRIST[side]; hb.tail = WRIST[side] + DIRL[side] * 0.02; hb.parent = b
        bb_ = eb.new(nm.replace("Arm", "HandBall")); bb_.head = BALL[side]; bb_.tail = BALL[side] + DIRL[side] * 0.015; bb_.parent = hb
        if side < 0:
            for k in range(2 * SOFT_N):
                sb = eb.new(f"SleeveSoft_R_{k}"); sb.head = soft_pos(k); sb.tail = soft_pos(k) + DIRL[side] * 0.01; sb.parent = b
    fb = eb.new("BagFlap"); fb.head = FLAP_HINGE; fb.tail = FLAP_HINGE + FLAP_AXIS * 0.02; fb.parent = b0
    xb = eb.new("BagFlapAxis"); xb.head = FLAP_HINGE + FLAP_AXIS * 0.02; xb.tail = FLAP_HINGE + FLAP_AXIS * 0.03; xb.parent = b0
    mb = eb.new("BagMouth"); mb.head = BAG_MOUTH; mb.tail = BAG_MOUTH + Vector((0, 0, 0.02)); mb.parent = b0
    fr = eb.new("BagFront"); fr.head = BAG_MOUTH + BAG_FRONT * 0.02; fr.tail = BAG_MOUTH + BAG_FRONT * 0.03; fr.parent = b0
    hd = eb.new("Head"); hd.head = NECK; hd.tail = NECK + Vector((0, 0, 0.04)); hd.parent = b0
    bpy.ops.object.mode_set(mode='OBJECT')
for ob in [body] + eyes:
    ob.parent = rig
    m = ob.modifiers.new("Armature", 'ARMATURE'); m.object = rig

# 材質名を Unity 向けにそろえ、色を JSON に
matinfo = {}
for m in set(sum([list(o.data.materials) for o in [body] + eyes], [])):
    nn = MATNAME.get(m.name, "Nspire_" + str(abs(hash(m.name)) % 1000))
    b = m.node_tree.nodes.get("Principled BSDF") if m.use_nodes else None
    colr = list(b.inputs["Base Color"].default_value) if b else list(m.diffuse_color)
    matinfo[nn] = {"color": [round(c, 4) for c in colr], "roughness": round(b.inputs["Roughness"].default_value if b else 0.6, 3),
                   "metallic": round(b.inputs["Metallic"].default_value if b else 0.0, 3), "blender_name": m.name}
    m.name = nn
json.dump(matinfo, open(os.path.join(OUT_DIR, "materials.json"), "w"), ensure_ascii=False, indent=1)

def export(objs, path):
    for o in bpy.context.view_layer.objects: o.select_set(False)
    for o in objs: o.select_set(True)
    bpy.context.view_layer.objects.active = objs[0]
    bpy.ops.export_scene.fbx(filepath=path, use_selection=True, object_types={'ARMATURE', 'MESH'},
                             use_mesh_modifiers=True, add_leaf_bones=False, bake_anim=False,
                             apply_scale_options='FBX_SCALE_UNITS', axis_forward='-Z', axis_up='Y',
                             mesh_smooth_type='FACE', use_armature_deform_only=True)

bpy.context.window.scene = out
export([rig, body] + eyes, os.path.join(OUT_DIR, "Nspire_Character.fbx"))

# ---- フタ (ヒンジ = 奥 +Y の上辺) ----
lid_src = bpy.data.objects["Cube.029"]
bm, _ = world_bm(lid_src)
e = lid_src.evaluated_get(dg); me = e.to_mesh(); lv = [e.matrix_world @ v.co for v in me.vertices]; e.to_mesh_clear()
HY = max(v.y for v in lv); HZ = max(v.z for v in lv)
floor_top = max((bpy.data.objects["Cube.028"].matrix_world @ v.co).z for v in bpy.data.objects["Cube.028"].data.vertices)
bm.transform(Matrix.Scale(S, 4) @ Matrix.Translation(-Vector((lid_src.matrix_world.translation.x, HY, HZ))))
lme = bpy.data.meshes.new("Nspire_HatchLid"); bm.to_mesh(lme); bm.free()
lid_mat = bpy.data.materials.new("Nspire_HatchLid"); lid_mat.diffuse_color = (0.85, 0.85, 0.85, 1); lme.materials.append(lid_mat)
lid = bpy.data.objects.new("Nspire_HatchLid", lme); col.objects.link(lid)
export([lid], os.path.join(OUT_DIR, "Nspire_HatchLid.fbx"))
xs = [v.x for v in lv]; ys = [v.y for v in lv]; zs_ = [v.z for v in lv]
dims = {"scale": S, "lid_size": [(max(xs) - min(xs)) * S, (max(ys) - min(ys)) * S, (max(zs_) - min(zs_)) * S],
        "lid_top_below_floor": (floor_top - HZ) * S,
        "hover_tail_tip_above_floor": (C[0].objects[0].users_collection[0] and (ZMIN - floor_top)) * S,
        "char_height": HEIGHT_M, "tail_top": T_TOP}
# 袖の当たり判定用: ベルトの中心線 (約 5mm おき) と太さ、骨の位置 (書き出し座標, m)
_sl = [(Vector(p) - Vector((PX, PY, ZMIN))) * S for p in STRAP_CHAIN]
_dec = [_sl[0]]
for p in _sl[1:]:
    if (p - _dec[-1]).length >= 0.005: _dec.append(p)
if (_dec[-1] - _sl[-1]).length > 1e-4: _dec.append(_sl[-1])
dims["strap_line"] = [list(p) for p in _dec]
dims["strap_radius"] = newbag.STRAP_R * S
dims["bones"] = {b.name: list(b.head_local) for b in arm_d.bones}
json.dump(dims, open(os.path.join(OUT_DIR, "dims.json"), "w"), indent=1)
print("EXP dims", dims)
print("EXP tris", {o.name: sum(len(p.vertices) - 2 for p in o.data.polygons) for o in [body] + eyes + [lid]})
# 確認用 blend (このシーンだけ)
for sc in list(bpy.data.scenes):
    if sc != out: bpy.data.scenes.remove(sc)
bpy.ops.outliner.orphans_purge(do_recursive=True)
bpy.ops.wm.save_as_mainfile(filepath=OUT_BLEND, copy=True)
print("EXP SAVED")
