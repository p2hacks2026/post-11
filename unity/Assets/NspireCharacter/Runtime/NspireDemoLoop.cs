using System.Collections;
using UnityEngine;

namespace Nspire.Character
{
    /// <summary>
    /// デモ用: 出てくる → カバンをゴソゴソ (読み込み中) → ウィンドウを 1 枚ずつ取り出す → しまう → バイバイして帰る、をくり返す。
    /// 本番では使わない。
    /// </summary>
    public class NspireDemoLoop : MonoBehaviour
    {
        public NspireHatch hatch;
        [Tooltip("仮のウィンドウの絵 (全部まとめて 1 回で出す)")] public Texture[] windowTextures;
        public float waitClosed = 1.2f;
        [Tooltip("最初にゴソゴソ探す秒数 (読み込み中のつもり)")] public float firstSearchTime = 2.6f;
        [Tooltip("全部出したあと見せておく秒数")] public float showTime = 3f;

        IEnumerator Start()
        {
            if (!hatch) hatch = FindAnyObjectByType<NspireHatch>();
            if (!hatch) yield break;
            var bag = hatch.character ? hatch.character.GetComponent<NspireBagPresenter>() : null;
            while (true)
            {
                yield return new WaitForSeconds(waitClosed);
                hatch.Open();
                while (hatch.IsBusy) yield return null;
                yield return new WaitForSeconds(0.6f);

                if (bag && windowTextures != null && windowTextures.Length > 0)
                {
                    bag.StartSearch();
                    yield return new WaitForSeconds(firstSearchTime);
                    bag.ShowWindows(windowTextures);
                    bag.EndSearch();
                    while (bag.IsBusy) yield return null;
                    yield return new WaitForSeconds(showTime);
                    bag.HideAll();
                    while (bag.IsBusy) yield return null;
                    yield return new WaitForSeconds(0.4f);
                }

                hatch.Close();
                yield return null;
                while (hatch.IsBusy || hatch.IsOpen) yield return null;
            }
        }
    }
}
