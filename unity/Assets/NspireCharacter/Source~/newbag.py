# 新しいカバン (Cube.033 本体 / Cube.034 フタ / バッグ_留め具.006) を表情1 のキャラへ、表情2 での置き方 (Cube.038) と同じ位置に付ける
import bpy
from mathutils import Vector, Matrix
O = bpy.data.objects
HINGE_LOCAL = Vector((0.0, 0.4553, 1.2572))     # 本体ローカルでのフタの軸 (閉じ Cube.034 → 開き Cube.037 から求めた)
HINGE_AXIS_LOCAL = Vector((-1.0, 0.0, 0.0))     # この軸まわりに +84° で開く
OPEN_ANGLE = 84.17

def assemble(coll, root1, subsurf_levels=2):
    r2 = O["nspire_表情2_にっこり_Root"]
    Tb = root1.matrix_world @ r2.matrix_world.inverted() @ O["Cube.038"].matrix_world
    Tb = Tb @ Matrix.Translation((0.0, -0.08, 0.0))          # スカートにめり込まないよう、ほんの少し前へ
    B0 = O["Cube.033"].matrix_world
    X = Tb @ B0.inverted()                      # サンプルの閉じたカバン → キャラの位置
    out = {}
    for src, name in (("Cube.033", "NewBag_Body"), ("Cube.034", "NewBag_Lid"), ("バッグ_留め具.006", "NewBag_Clasp")):
        s = O[src]
        o = s.copy(); o.data = s.data.copy(); o.name = name
        o.parent = None
        o.matrix_world = X @ s.matrix_world
        for m in o.modifiers:
            if m.type == 'SUBSURF':
                m.levels = min(m.levels, subsurf_levels); m.render_levels = min(m.render_levels, subsurf_levels)
        coll.objects.link(o)
        out[name] = o
    out["hinge_world"] = Tb @ HINGE_LOCAL
    out["hinge_axis_world"] = (Tb.to_3x3() @ HINGE_AXIS_LOCAL).normalized()
    out["body_matrix"] = Tb
    return out

import math
from mathutils.bvhtree import BVHTree

STRAP_TOP = Vector((-5.392, 0.057, 8.681))      # 元のストラップが左肩を越える位置 (表情1)
STRAP_R = 0.04                                  # ストラップの太さ (半径, Blender 単位)
OBSTACLES = ["巫女_胴体", "巫女_身ごろ_スカート", "巫女_身ごろ_上ふち", "Cube", "Cube.002", "Cube.003", "Cube.004"]

def _bvh(objs):
    dg = bpy.context.evaluated_depsgraph_get(); vs = []; fs = []
    for o in objs:
        e = o.evaluated_get(dg); m = e.to_mesh(); off = len(vs)
        vs += [o.matrix_world @ v.co for v in m.vertices]
        fs += [[off + i for i in p.vertices] for p in m.polygons]
        e.to_mesh_clear()
    return BVHTree.FromPolygons(vs, fs)

# ストラップの通り道 (表情1 の Root からの相対位置, Blender 単位)。胸の「!」と「¡」の間 → 左肩 (頭の下) → 背中 → 右の脇腹 (袖の内側)
STRAP_WAYPOINTS = [(0.04, -0.78, 2.05), (0.10, -0.72, 2.35), (0.20, -0.62, 2.66),
                   (0.55, -0.35, 2.95), (0.75, 0.05, 3.00), (0.6, 0.42, 2.80), (0.15, 0.62, 2.30),
                   (-0.35, 0.64, 1.55), (-0.80, 0.52, 1.0), (-1.08, -0.05, 0.95)]   # 右の脇腹は袖より下を通る

def _catmull(pts, n_per):
    out = []
    P = [pts[0]] + pts + [pts[-1]]
    for i in range(1, len(P) - 2):
        p0, p1, p2, p3 = P[i - 1], P[i], P[i + 1], P[i + 2]
        for k in range(n_per):
            t = k / n_per; t2 = t * t; t3 = t2 * t
            out.append(0.5 * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3))
    out.append(pts[-1])
    return out

def build_strap(coll, nb, root1, gap=0.02):
    stem = lambda n: n if n in ("Cube", "Cube.002", "Cube.003", "Cube.004") else n.split('.')[0]
    obs = [o for o in coll.objects if o.type == 'MESH' and stem(o.name) in OBSTACLES]
    tree = _bvh(obs)
    trees = [_bvh([o]) for o in obs]                       # 部品ごと (重なった面のどれにも埋まらないように)
    head = _bvh([o for o in coll.objects if o.type == 'MESH' and o.name.split('.')[0] == "巫女_頭"])
    Tb = nb["body_matrix"]
    # カバンの口を原点に、カバンの向き (x: 横, f: 前, 上) で mm 指定した点を Blender 座標へ
    S_M = 0.05473                                           # 1 Blender 単位 = 0.05473 m (書き出しの縮尺)
    mouth = Tb @ Vector((0.0, 0.0, 0.98))
    bx = (Tb.to_3x3() @ Vector((1.0, 0.0, 0.0))).normalized()
    bf = (Tb.to_3x3() @ Vector((0.0, -1.0, 0.0))).normalized()
    up = Vector((0, 0, 1))
    def bagmm(x, f, z): return mouth + (bx * x + bf * f + up * z) / 1000.0 / S_M
    # 両端は本体の横 (フタより下) に付け、フタの幅 (±24mm) より外を通って胸へ (フタが開いても当たらない)
    A_in = Tb @ Vector((0.96, 0.0, 0.25))
    A_out = Tb @ Vector((-0.96, 0.0, 0.25))
    inner = [A_in, bagmm(27, 0, -5), bagmm(29.5, -8, 5), bagmm(30, -20, 13)]
    outer = [bagmm(-30, -4, -18), bagmm(-28, -1, -12), A_out]
    R = Vector((root1.location.x, 0.0, root1.location.z))
    import os, json
    wps = list(STRAP_WAYPOINTS)
    side = os.environ.get("NSPIRE_SIDE")
    if side: wps = wps[:-3] + [tuple(w) for w in json.loads(side)]
    outer_env = os.environ.get("NSPIRE_OUTER")
    if outer_env: outer = [bagmm(*w) for w in json.loads(outer_env)] + [A_out]
    nfix_out = (len(outer) - 1) * 14
    way = inner + [R + Vector(w) for w in wps] + outer
    nfix_in, nfix_out = (len(inner) - 1) * 14, (len(outer) - 1) * 14
    chain = _catmull(way, 14)
    # 端の固定部分以外を細かく (約 1.6mm 間隔) に並べ直す
    def resample(pts, step):
        out = [pts[0]]; acc = 0.0
        for k in range(1, len(pts)):
            a_, b_ = pts[k - 1], pts[k]; L = (b_ - a_).length; t = 0.0
            while acc + (L - t) >= step:
                t += step - acc; acc = 0.0
                out.append(a_ + (b_ - a_) * (t / L))
            acc += L - t
        if (out[-1] - pts[-1]).length > 1e-6: out.append(pts[-1])
        return out
    head_part, mid, tail_part = chain[:nfix_in], chain[nfix_in:len(chain) - nfix_out], chain[len(chain) - nfix_out:]
    mid = resample(mid, 0.03)
    chain = head_part + mid + tail_part
    off = STRAP_R + gap
    def outward(co, nr):                                  # 法線が内向きの面 (スカート等) でも体の外へ押す
        rad = Vector((co.x - root1.location.x, co.y - root1.location.y, 0.0))
        return -nr if rad.length > 1e-6 and nr.dot(rad) < 0 else nr
    for it in range(60):
        new = chain[:]
        for j in range(nfix_in, len(chain) - nfix_out):
            new[j] = chain[j] * 0.5 + (chain[j - 1] + chain[j + 1]) * 0.25
        chain = new
        for j in range(nfix_in, len(chain) - nfix_out):
            co, nr, i, d = tree.find_nearest(chain[j])
            if co is not None:
                nr = outward(co, nr)
                sgn = (chain[j] - co).dot(nr)
                if it % 2 == 0 or sgn < off:
                    chain[j] = co + nr * off          # 体の表面から一定の距離へ
            for _ in range(2):
                for t in trees:
                    co, nr, i, d = t.find_nearest(chain[j])
                    if co is not None: nr = outward(co, nr)
                    if co is not None and d < off * 1.5 and (chain[j] - co).dot(nr) < off:
                        chain[j] = co + nr * off
            co, nr, i, d = head.find_nearest(chain[j])
            if co is not None and (chain[j] - co).dot(nr) < off + 0.14:
                chain[j] = co + nr * (off + 0.14)          # 頭を鞄の方へ向けても当たらないよう、頭からは少し離す
    cu = bpy.data.curves.new("NewBag_StrapCurve", 'CURVE'); cu.dimensions = '3D'
    sp = cu.splines.new('POLY'); sp.points.add(len(chain) - 1)
    for j, p in enumerate(chain): sp.points[j].co = (p.x, p.y, p.z, 1.0)
    cu.bevel_depth = STRAP_R; cu.bevel_resolution = 1; cu.use_fill_caps = True
    co_ = bpy.data.objects.new("NewBag_StrapTmp", cu); coll.objects.link(co_)
    dg = bpy.context.evaluated_depsgraph_get()
    me = bpy.data.meshes.new_from_object(co_.evaluated_get(dg))
    bpy.data.objects.remove(co_); bpy.data.curves.remove(cu)
    mat = bpy.data.materials.get("バッグ_ベルト")
    me.materials.clear(); me.materials.append(mat)
    for p in me.polygons: p.use_smooth = True
    o = bpy.data.objects.new("NewBag_Strap", me); coll.objects.link(o)
    return o, chain
