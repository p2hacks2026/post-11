using UnityEditor;
using UnityEngine;

namespace Nspire.Character.Editor
{
    [CustomEditor(typeof(NspireHatch))]
    public class NspireHatchEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var h = (NspireHatch)target;
            EditorGUILayout.Space();
            using (new EditorGUI.DisabledScope(!Application.isPlaying))
            {
                EditorGUILayout.LabelField("確認 (再生中のみ)", EditorStyles.boldLabel);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("出てくる (Open)")) h.Open();
                    if (GUILayout.Button("帰る (Close)")) h.Close();
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("呼ぶ「！」(Call)")) h.Call();
                    if (GUILayout.Button("みんなにバイバイ")) h.SayByeToEveryone();
                }
                if (h.character)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button("まる目")) h.character.SetExpression(NspireExpression.Maru);
                        if (GUILayout.Button("にっこり")) h.character.SetExpression(NspireExpression.Nikkori);
                        if (GUILayout.Button("ぎゅっ")) h.character.SetExpression(NspireExpression.Gyu);
                    }
                }
            }
        }
    }

    [CustomEditor(typeof(NspireCharacter))]
    public class NspireCharacterEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var c = (NspireCharacter)target;
            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("まる目")) { Undo.RecordObject(c, "Expression"); c.SetExpression(NspireExpression.Maru); }
                if (GUILayout.Button("にっこり")) { Undo.RecordObject(c, "Expression"); c.SetExpression(NspireExpression.Nikkori); }
                if (GUILayout.Button("ぎゅっ")) { Undo.RecordObject(c, "Expression"); c.SetExpression(NspireExpression.Gyu); }
            }
        }
    }
}
