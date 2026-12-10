using System;
using TMPro;
using UnityEditor;
using UnityEditor.Events;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace KomariAR.EditorTools
{
    public static partial class WindowPrototypeBuilder
    {
        // 位置は CheekRestTrigger が起動後に頭の前へ置き直す。ここではシーンを開いたときの目安として同じ位置に置く。掴んで動かせる。
        const float k_CheekRestDebugWidth = 900f;
        const float k_CheekRestDebugHeight = 600f;

        // 頬杖のデバッグ（窓・CSV・印・試験モード）を使うか。シーンを作り直すとこの値になる。
        // 発表用ビルドでは false にして、Setup > 2 でシーンを作り直してからビルドする。
        const bool k_CheekRestDebug = true;

        /// <summary>頬杖の判定（CheekRestTrigger）と、そのデバッグ用の窓をシーンに作る。</summary>
        static void BuildCheekRest(GameObject consultWindow, Camera cam, VoiceInput voice)
        {
            var font = ConsultFontUtility.EnsureNotoSansJpFontAsset();
            if (font == null)
                throw new InvalidOperationException("Noto Sans JP の TMP フォントを用意できませんでした。");

            var rounded = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            var shell = CreateWindowShell("CheekRestDebugWindow", k_CheekRestDebugWidth, k_CheekRestDebugHeight, rounded);
            shell.window.title = "頬杖デバッグ";

            // 閉じると出し直す手段が無いので、閉じるボタンは出さない。
            var close = FindChild(shell.root.transform, "CloseButton");
            if (close != null)
                close.gameObject.SetActive(false);

            const float margin = 20f, gap = 12f, buttonHeight = 64f, reactionHeight = 110f;

            var status = CreateText("Status", shell.body, string.Empty, 20f, TextAlignmentOptions.TopLeft);
            Stretch(status.rectTransform, 24f, 24f, k_TitleBarHeight + 12f, margin + buttonHeight + reactionHeight + 12f);
            status.textWrappingMode = TextWrappingModes.Normal;
            // フォントが細い（Thin）ので、太字にして読みやすくする。20 pt の太字でも枠に収まる。
            status.fontStyle = FontStyles.Bold;

            var reaction = CreateText("Reaction", shell.body, string.Empty, 48f, TextAlignmentOptions.Center);
            reaction.fontStyle = FontStyles.Bold;
            reaction.color = new Color(1f, 0.85f, 0.3f, 1f);
            var reactionRect = reaction.rectTransform;
            reactionRect.anchorMin = new Vector2(0f, 0f);
            reactionRect.anchorMax = new Vector2(1f, 0f);
            reactionRect.pivot = new Vector2(0.5f, 0f);
            reactionRect.sizeDelta = new Vector2(-margin * 2f, reactionHeight);
            reactionRect.anchoredPosition = new Vector2(0f, margin + buttonHeight + 6f);

            var buttonWidth = (k_CheekRestDebugWidth - k_Border * 2f - margin * 2f - gap) / 2f;
            var x = margin;
            Button AddButton(string name, string text)
            {
                var button = CreateButton(name, shell.body, rounded, text, 24f, k_ButtonNormal, k_ButtonHighlighted, k_ButtonPressed);
                var rect = button.GetComponent<RectTransform>();
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.zero;
                rect.pivot = Vector2.zero;
                rect.sizeDelta = new Vector2(buttonWidth, buttonHeight);
                rect.anchoredPosition = new Vector2(x, margin);
                x += buttonWidth + gap;
                return button;
            }

            var markerButton = AddButton("MarkerButton", "印（0）");
            var testModeButton = AddButton("TestModeButton", "試験モード: オン");

            foreach (var text in shell.root.GetComponentsInChildren<TextMeshProUGUI>(true))
                text.font = font;

            var direction = Quaternion.AngleAxis(CheekRestTrigger.DebugWindowYawDegrees, Vector3.up) * Vector3.forward;
            var position = direction * CheekRestTrigger.DebugWindowDistanceMeters + Vector3.up * CheekRestTrigger.DebugWindowHeightOffsetMeters;
            shell.root.transform.SetPositionAndRotation(position, Quaternion.LookRotation(position.normalized, Vector3.up));

            var trigger = new GameObject("CheekRestTrigger").AddComponent<CheekRestTrigger>();
            var so = new SerializedObject(trigger);
            so.FindProperty("m_ConsultWindow").objectReferenceValue =
                consultWindow != null ? consultWindow.GetComponent<ConsultWindowBridge>() : null;
            so.FindProperty("m_Head").objectReferenceValue = cam != null ? cam.transform : null;
            so.FindProperty("m_VoiceInput").objectReferenceValue = voice;
            so.FindProperty("m_DebugWindow").objectReferenceValue = shell.root;
            so.FindProperty("m_StatusLabel").objectReferenceValue = status;
            so.FindProperty("m_ReactionLabel").objectReferenceValue = reaction;
            so.FindProperty("m_MarkerLabel").objectReferenceValue = markerButton.GetComponentInChildren<TextMeshProUGUI>();
            so.FindProperty("m_TestModeLabel").objectReferenceValue = testModeButton.GetComponentInChildren<TextMeshProUGUI>();
            so.FindProperty("m_Debug").boolValue = k_CheekRestDebug;
            so.ApplyModifiedPropertiesWithoutUndo();

            UnityEventTools.AddPersistentListener(markerButton.onClick, new UnityAction(trigger.AddMarker));
            UnityEventTools.AddPersistentListener(testModeButton.onClick, new UnityAction(trigger.ToggleTestMode));
        }
    }
}
