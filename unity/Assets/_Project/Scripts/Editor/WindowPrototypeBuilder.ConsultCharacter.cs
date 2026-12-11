using System;
using KomariAR.ConsultCharacter;
using KomariAR.FistGrab;
using KomariAR.RadialMenu;
using Nspire.Character;
using Nspire.Chat;
using TMPro;
using UnityEditor;
using Unity.XR.CoreUtils;
using UnityEditor.Events;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;
using Object = UnityEngine.Object;

namespace KomariAR.EditorTools
{
    public static partial class WindowPrototypeBuilder
    {
        /// <summary>
        /// 相談をキャラクターで見せる部品（穴とキャラ・チャット窓・つなぎ役）をシーンに作り、
        /// ラジアルメニューの「キャラクター」につなぐ。位置は相談を始めるときに ConsultCharacterPresenter が頭の前へ置く。
        /// </summary>
        static void BuildConsultCharacter(GameObject consultWindow, Camera cam)
        {
            var bridge = consultWindow.GetComponent<ConsultWindowBridge>();
            if (bridge == null)
                throw new InvalidOperationException("相談の窓に ConsultWindowBridge がありません。");
            var hatchPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(KomariPaths.NspireHatchPrefabPath);
            if (hatchPrefab == null)
                throw new InvalidOperationException($"キャラクターのプレハブがありません: {KomariPaths.NspireHatchPrefabPath}");
            var font = ConsultFontUtility.EnsureNotoSansJpFontAsset();
            if (font == null)
                throw new InvalidOperationException("Noto Sans JP の TMP フォントを用意できませんでした。");

            var root = new GameObject("Consult Character");

            var hatchGo = (GameObject)PrefabUtility.InstantiatePrefab(hatchPrefab);
            hatchGo.transform.SetParent(root.transform, false);
            hatchGo.SetActive(false);   // 相談している間だけ出す
            var hatch = hatchGo.GetComponent<NspireHatch>();

            var window = BuildConsultChatWindow(root.transform, cam, font, out var windowRoot);

            var backend = root.AddComponent<ConsultChatBackend>();
            var session = root.AddComponent<NspireChatSession>();
            session.window = window;
            session.backend = backend;
            session.fallbackBackend = null;   // 相談の返事だけを出す（決まり文句の返事は混ぜない）
            session.character = hatch.character;
            session.hatch = hatch;

            var presenter = root.AddComponent<ConsultCharacterPresenter>();
            var so = new SerializedObject(presenter);
            so.FindProperty("m_Bridge").objectReferenceValue = bridge;
            so.FindProperty("m_Hatch").objectReferenceValue = hatch;
            so.FindProperty("m_Window").objectReferenceValue = window;
            so.FindProperty("m_WindowRoot").objectReferenceValue = windowRoot;
            so.FindProperty("m_Session").objectReferenceValue = session;
            so.FindProperty("m_Backend").objectReferenceValue = backend;
            so.FindProperty("m_Head").objectReferenceValue = cam != null ? cam.transform : null;
            so.ApplyModifiedPropertiesWithoutUndo();

            var radialMenu = Object.FindFirstObjectByType<RadialMenuController>(FindObjectsInactive.Include);
            if (radialMenu != null)
                UnityEventTools.AddPersistentListener(radialMenu.characterRequested, presenter.CallCharacter);
            else
                Debug.LogWarning("ラジアルメニューが見つからず、メニューからキャラクターを呼べません。");

            BuildCharacterTouch(root, hatch, cam);
        }

        /// <summary>
        /// キャラを手で撫でる・押す・つまんで引っ張る（キャラに付いている NspireTouch）に、XR Hands の手の位置を渡す。
        /// キャラに手が近い間は、その手の遠くを指す光線を止める（後ろの窓をつかまないように）。
        /// </summary>
        static void BuildCharacterTouch(GameObject root, NspireHatch hatch, Camera cam)
        {
            var touch = hatch.character != null ? hatch.character.GetComponent<NspireTouch>() : null;
            if (touch == null)
            {
                Debug.LogWarning("キャラクターに NspireTouch がないため、手で触れません。");
                return;
            }

            var handsFeed = root.AddComponent<NspireXRHandsTouch>();
            handsFeed.touch = touch;   // キャラは隠れている間もあるので、探させずに渡しておく

            var rig = cam != null ? cam.GetComponentInParent<XROrigin>() : null;
            var rigGo = rig != null ? rig.gameObject : null;
            var left = RadialMenuBuilder.FindHandInteractor(rigGo, InteractorHandedness.Left);
            var right = RadialMenuBuilder.FindHandInteractor(rigGo, InteractorHandedness.Right);
            if (left == null || right == null)
                Debug.LogWarning("手の NearFarInteractor が見つからず、キャラに触れている間も光線が出たままになります。");

            var guard = root.AddComponent<CharacterTouchRayGuard>();
            var so = new SerializedObject(guard);
            so.FindProperty("m_Touch").objectReferenceValue = touch;
            so.FindProperty("m_LeftInteractor").objectReferenceValue = left;
            so.FindProperty("m_RightInteractor").objectReferenceValue = right;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>
        /// キャラのチャット窓。中身は起動時に NspireChatWindow が作る。手の光線とつつきで押せるようにする。
        /// ほかの窓と同じく、根をグーでつかんで動かす・両手で大きさを変える・投げることができる（投げても割れずに止まる）。
        /// 手を近づけてつかめるのはタイトルバーの帯だけ（ブラウザや Mac の窓と同じ）。中身の上では、近くでもピンチでボタンを押せる。
        /// </summary>
        static NspireChatWindow BuildConsultChatWindow(Transform parent, Camera cam, TMP_FontAsset font, out Transform windowRoot)
        {
            var root = new GameObject("Consult Chat Window");
            root.transform.SetParent(parent, false);
            windowRoot = root.transform;

            var go = new GameObject("Chat Canvas", typeof(RectTransform));
            go.transform.SetParent(root.transform, false);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = cam;
            go.AddComponent<TrackedDeviceGraphicRaycaster>();

            var window = go.AddComponent<NspireChatWindow>();
            window.title = "相談";
            window.fontOverride = font;
            window.addGraphicRaycaster = false;   // マウス用は使わない
            window.closeOnCloseButton = false;    // × は相談を閉じる（閉じたら窓も閉じる）

            var sizeMeters = window.size * window.metersPerUnit;
            var grab = AddWindowGrab(root, sizeMeters, out var box);
            // 当たり判定が手の近くにあると、XRI はピンチの光線を止める。中身のボタンを押せるよう、つかむ所は上の帯だけにする。
            var gripHeight = NspireChatWindow.TitleBarHeight * window.metersPerUnit;
            box.size = new Vector3(sizeMeters.x, gripHeight, box.size.z);
            box.center = new Vector3(0f, (sizeMeters.y - gripHeight) * 0.5f, box.center.z);
            FistGrabBuilder.AttachToWindowShell(root, grab, null, (RectTransform)go.transform, null, canShatter: false);

            var gate = root.AddComponent<ConsultChatWindowGrab>();
            var so = new SerializedObject(gate);
            so.FindProperty("m_Window").objectReferenceValue = window;
            so.FindProperty("m_Grab").objectReferenceValue = grab;
            so.FindProperty("m_Collider").objectReferenceValue = box;
            so.FindProperty("m_Throw").objectReferenceValue = root.GetComponent<WindowThrow>();
            so.ApplyModifiedPropertiesWithoutUndo();
            return window;
        }
    }
}
