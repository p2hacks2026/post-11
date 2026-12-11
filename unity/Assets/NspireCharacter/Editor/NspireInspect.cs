using UnityEditor;
using UnityEngine;

namespace Nspire.Character.Editor
{
    /// <summary>モデルの取り込み状態を Console に出す (確認用)。</summary>
    public static class NspireInspect
    {
        [MenuItem("Tools/!nspire/Inspect Models (log)")]
        public static void Inspect()
        {
            foreach (var guid in AssetDatabase.FindAssets("t:Model Nspire_"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Debug.Log($"[NSP] model {path} rot={go.transform.localRotation.eulerAngles} scale={go.transform.localScale}");
                foreach (var t in go.GetComponentsInChildren<Transform>(true))
                    Debug.Log($"[NSP]   {Path(t)} pos={t.localPosition.ToString("F4")} rot={t.localRotation.eulerAngles.ToString("F1")} scl={t.localScale.ToString("F3")}");
                var inst = (GameObject)Object.Instantiate(go);
                foreach (var r in inst.GetComponentsInChildren<Renderer>(true))
                {
                    var b = r.bounds;
                    string extra = "";
                    if (r is SkinnedMeshRenderer s)
                        extra = $" bones={s.bones.Length} root={(s.rootBone ? s.rootBone.name : "-")} mats={string.Join(",", System.Array.ConvertAll(s.sharedMaterials, m => m ? m.name : "null"))}";
                    if (r is MeshRenderer)
                        extra = $" mats={string.Join(",", System.Array.ConvertAll(r.sharedMaterials, m => m ? m.name : "null"))}";
                    Debug.Log($"[NSP]   R {r.name} {r.GetType().Name} center={b.center.ToString("F4")} size={b.size.ToString("F4")}{extra}");
                }
                Object.DestroyImmediate(inst);
            }
        }

        static string Path(Transform t) => t.parent ? Path(t.parent) + "/" + t.name : t.name;
    }
}
