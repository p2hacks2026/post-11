# NspireCharacter — !nspire のキャラクター (Unity 組み込み用)

床・机・壁の平面に「穴とフタ」を置き、フタがパカっと開いてキャラが浮かび上がる / 沈んで帰る、までを入れたパッケージです。

## アプリの状態と、呼ぶもの (早見表)

動きはこちらで全部入っています。アプリ側は、状態が変わったときに下を呼ぶだけです。

| アプリの状態 | 呼ぶもの | キャラの動き |
|---|---|---|
| 思考の停滞を検出した | `hatch.Peek()` | フタを少し開けて顔だけのぞかせる |
| ノックなどで呼ばれた | `hatch.Open()` | 全部出てくる |
| LLM の返事を待っている | `session.Send(text)` (自動) / 単体なら `character.SetThinking(true)` | ふつうの顔 (まる目) で下を向き、ゆっくり首をかしげて考える |
| 返事が届きはじめた | 自動 / 単体なら `character.SetThinking(false)` | 顔を上げてにっこり |
| 参考資料を探している (Web 検索中) | `session.BeginMaterialSearch()` | カバンをゴソゴソ |
| 参考資料・ページが見つかった | `session.ShowMaterials(tex1, tex2)` | カバンから資料を取り出して見せる (探し始めていなければ、ゴソゴソから) |
| 資料が見つからなかった | `session.CancelMaterialSearch()` | ゴソゴソをやめて戻る |
| ヒントが終わった | `hatch.Close()` | バイバイして、穴の奥まで沈んで見えなくなってからフタが閉じる |
| 「みんなにバイバイって言って」と頼まれた (LLM が読み取る) | `hatch.SayByeToEveryone()` | ユーザーの反対側を向き、にっこり手を振って、そのまま帰る |
| ユーザーがキャラを呼んだ | `hatch.Call()` | 床から「！」が出る → フタの上へ跳ねる → キャラがのぞく。のぞいた後は `Peek()` と同じ |
| ユーザーが手で触った | 手の位置を渡すだけ (下の「触る」) | 撫でる → にっこり / 押す → 押されて動く / つまんで引っ張る → 伸びてついてくる |

**カバンをゴソゴソするのは資料を見せるときだけ**です (考え中はしません)。

## 呼ぶ: 「！」が出てのぞく (`hatch.Call()`)

呼ぶきっかけ (声・ボタン・ジェスチャーなど) はアプリ側で作り、呼ばれたら 1 行だけ書きます。
```csharp
hatch.PlaceOnPlane(point, normal, head);   // まだ置いていなければ
hatch.Call();
```
- のぞききると `onPeeked` が呼ばれます。そこから先 (チャットを開く、`Open()` で全部出る、`Close()` で帰る) は `Peek()` のときと同じです。
- 呼んでからフタが開き始めるまで約 0.9 秒、のぞききるまで約 2.9 秒。「！」はのぞいた 0.5 秒後に消えます。
- もう出ているときに呼んでも何も起きません。「！」の途中で `Close()` すると、「！」だけ消えて終わります。途中で `Open()` すると、のぞいてから全部出てきます。
- AI の方から声をかけるとき (手が止まったのを見つけたとき) は、今までどおり `hatch.Peek()` (「！」なし)。
- 調整: `NspireHatch` と同じ所に付いている `NspireCallMark` の `height` (大きさ) / `hoverHeight` / `riseTime` / `wiggleTime` / `hopTime`、`NspireHatch` の `callMarkStay`。色は材質 `Nspire_Mark`。

## みんなにバイバイ (`hatch.SayByeToEveryone()`)

言葉の聞き取りは入っていません。LLM が頼みを読み取ったら (ツール呼び出しなど)、1 行だけ呼んでください。
```csharp
hatch.onSayBye.AddListener(() => PlayVoice("みんな、バイバイ！"));   // 振り向いて手を振り始めた瞬間。声や文字はアプリ側で出す
hatch.SayByeToEveryone();
```
- 流れ: 振り向く (1.4 秒) → `onSayBye` → 手を振る (2.8 秒) → 背を向けたまま沈む → フタが閉じる → `onClosed`。
- のぞいているだけのときは、全部出てきてから始めます。出ている資料は、その場に残してから始めます (`leaveWindowsOnClose` がオフなら、しまってから)。閉じているとき・帰る途中は何もせず `false` を返します。
- 向き: 何もしなければユーザーの真反対。見ている人たちの場所が分かるなら `hatch.audience` に入れるとそちらを向きます。壁に置いたときは、反対側が壁なので、ユーザーの方を向いたまま手を振ります。
- 手を振り終わるまで `hatch.IsSayingBye` が true です。チャットのウィンドウは自動では閉じないので、false になったら閉じてください。
- 声が長いときは `byeWaveDuration` をのばしてください。

## 触る: 撫でる・押す・引っ張る (`NspireTouch`)

キャラのプレハブに付いています。アプリ側は手の位置を渡すだけです。

- **XR Hands (`com.unity.xr.hands`) を使っている場合**: シーンの空の GameObject に `NspireXRHandsTouch` を 1 つ付ければ終わりです。XR Hands が入っていないプロジェクトでは、このフォルダ (`Runtime/XRHands`) は自動でコンパイルから外れます。
- **PICO SDK などから直接取っている場合**: 毎フレーム、ワールド座標で渡します。
  ```csharp
  var touch = hatch.character.GetComponent<NspireTouch>();
  touch.SetHand(NspireHandSide.Right, palm, indexTip, middleTip, thumbTip);   // 見えない間は呼ばなくてよい (0.2 秒、つまんでいる間は 0.4 秒で離したことになる)
  ```

| 動作 | 判定 | 反応 |
|---|---|---|
| 撫でる | 頭から 2cm 以内で手を動かす | にっこりして、手の方へ頭を寄せる (のぞいているときもできる) |
| 押す | 指先・手のひらが体に当たる | 押された分だけ動いてかたむき、離すとゆれて戻る |
| 引っ張る | 親指と人さし指でつまんで動かす (頭・体・左右の手・しっぽ) | 伸びてついてくる。離すとゆれて戻る。26cm 以上引くとすぽっと抜ける |

- 強く押す・引っ張ると「ぎゅっ」の顔。触り終わると、元の表情に自分で戻ります (`SetExpression` の内容は変えません)。
- 音や振動は `onStrokeStarted` / `onPushed` / `onGrabbed` / `onReleased` に付けてください。`IsTouched` / `GrabbedPart` で状態も分かります。
- **ウィンドウをつかむ操作とぶつかるとき**は、`touch.IsHandNear(side)` (その手がキャラから 12cm 以内か、つまんでいる) の間はその手のウィンドウ操作とレイを止める (デモは `enableFarCasting` を切っている)、または `allowPull` / `allowPush` / `allowStroke` を切ってください。`touch.enabled = false` で全部止まります。
- PICO の設定: PXR_Manager の **Hand Tracking をオン**にしてください (このデモはオン)。
- ハンドトラッキングのふるえ・見失いの対策: `handSmoothing` / `lostGrace` / `noPushPinch`
- 調整: `maxPull` (引っ張れる量) / `wobbleFrequency`・`wobbleDamping` (戻るときのゆれ) / `pinchDistance` (つまむ判定) / `strongDistance` (ぎゅっの顔になる量)

## 入っているもの

| フォルダ | 中身 |
|---|---|
| `Prefabs/NspireHatch.prefab` | **これを使う。** 穴・フタ・キャラが入ったセット |
| `Prefabs/NspireCharacter.prefab` | キャラ単体 (表情・浮遊・しっぽ・ユーザーの方を向く) |
| `Runtime/` | `NspireHatch.cs` / `NspireCharacter.cs` / `NspireBagPresenter.cs` (カバンから出す) / `NspireGenieWindow.cs` (ニュルンと出る板) / `NspireDemoLoop.cs` (デモ用) |
| `Editor/` | 作り直しツールと Inspector のボタン |
| `Models/` | `Nspire_Character.fbx` (キャラ, 高さ 0.25 m) / `Nspire_HatchLid.fbx` (フタ) と寸法・色の JSON |
| `Materials/` | URP Lit のマテリアル、穴のマスク、穴の内側 |
| `Shaders/NspireDepthMask.shader` | 色を描かず深度だけ書くマスク (穴のまわりで平面の下を隠す) |
| `Demo/NspireDemo.unity` | 机の上で「出てくる → 表情を順に → 帰る」をくり返すデモ |
| `Source~/` | Blender 側の元データ (Unity には読み込まれない) |

## 必要なもの
- Unity 6000.3 系 + URP 17.3 (シェーダーは URP 専用)
- TextMesh Pro (チャットで使う)。まだなら Window > TextMeshPro > Import TMP Essential Resources
- XR / PICO のパッケージには依存していません (ユーザーの頭は `Camera.main` を使う)

## 本番プロジェクトへの入れ方
(チームのリポジトリには `unity/Assets/NspireCharacter` として入っているので、そこで使うときは 1 は不要です)
1. `NspireCharacter.unitypackage` を Unity にドラッグして Import する。または `NspireCharacter` フォルダを **`.meta` ごと** `Assets/` の下にコピーする (どちらも同じ中身。例: `Assets/NspireCharacter`)
2. `Demo/NspireDemo.unity` を開いて再生し、机の穴から出てくる → 表情が変わる → 帰る、を確認する
3. 自分のシーンに `Prefabs/NspireHatch.prefab` を置く (デモ用の `NspireDemoLoop` は使わない)
4. **MR パススルー**: カメラの背景を透明 (Solid Color, 黒, アルファ 0) にしておく。
   穴のまわりのマスクは色を描かないので、そこには現実の床や机がそのまま見え、平面の下にいるキャラだけが隠れます。

## スクリプトからの使い方

```csharp
using Nspire.Character;

public NspireHatch hatch;

// 平面検出の結果 (位置と法線) で置く。head を渡すと、その人の方を向いて出てくる
hatch.PlaceOnPlane(hitPosition, hitNormal, Camera.main.transform);

hatch.Open();    // フタが開いてキャラが出てくる (のぞいているときは、そこから全部出てくる)
hatch.Peek();    // フタを少し開けて、顔だけのぞかせる (両手を穴のふちにかける)。そのあと Open() で全部出る
hatch.Close();   // 笑顔で左手バイバイ → 沈む → 0.7 秒後にフタが閉じる
hatch.Toggle();

hatch.character.SetExpression(NspireExpression.Nikkori); // まる目 Maru / にっこり Nikkori / ぎゅっ Gyu
hatch.character.SetExpression(2);                         // int 版 (UnityEvent 用)
hatch.character.StartWave(2f);                            // いつでも左手でバイバイ (秒数)

bool open = hatch.IsOpen;   // 出ている (のぞいている・出てくる途中も含む)
bool busy = hatch.IsBusy;   // 出てくる途中 / のぞく途中 / 帰る途中
bool peek = hatch.IsPeeking;   // 顔だけのぞかせている
bool full = hatch.IsFullyOut;  // 全部出きっている
float k = hatch.EmergeProgress; // のぞいている = 0 〜 出きった = 1 (ウィンドウの高さを合わせるのに)
hatch.onPeeked.AddListener(...);   // のぞききったとき (ここでチャットを開くなど)
hatch.onOpened.AddListener(...);   // 出きったとき (ここでヒントのテキストを出すなど)
hatch.onClosed.AddListener(...);   // 帰りきったとき
```

- **床・机** (法線が上向き): フタは奥の辺を軸にパカっと開き、0.7 秒待ってからキャラがゆっくり出てきて、しっぽの先が平面から約 30 cm 上で浮かびます。
- **壁** (法線が横向き): フタは上の辺を軸に開き、キャラは壁から約 17 cm 前に出て、立ったまま浮かびます。
- キャラは常に「立ったまま」で、ユーザーの方へゆっくり向き直ります (`lookAtUser`)。
- 平面の検出そのもの (PICO の空間認識 / AR Foundation の平面など) はアプリ側で行い、結果を `PlaceOnPlane` に渡してください。

## カバンからウィンドウを出す (資料・ページを見せるときの演出)

キャラのプレハブには `NspireBagPresenter` が付いています。

```csharp
var bag = hatch.character.GetComponent<NspireBagPresenter>();

bag.StartSearch();              // カバンを開けてゴソゴソ探す (ぎゅっ顔)。資料を探している間ずっと続く
bag.ShowWindows(tex1, tex2, tex3);   // 見つけた! → フタを開けて、全部まとめて 1 回でニュルンと出す (にっこり)
bag.ShowWindow(texture);        // 1 枚ずつ追加もできる。同じフレームに続けて呼んだ分はまとめて 1 回で出る
bag.ShowWindow(texture, new Vector2(0.3f, 0.2f));   // 大きさ (m) を指定
bag.EndSearch();                // 探すのをやめてフタを閉じる (ShowWindows / ShowWindow のあとで呼ぶ)
bag.HideAll();                  // 出したウィンドウを、後に出したものから順にカバンへしまう
bool busy = bag.IsBusy;         // 動いている途中
bag.onWindowShown.AddListener(i => ...);   // i 枚目が出きったとき
```

- まとめて出すときは、`emergeStagger` (0.12 秒) ずつ少しずらして同時に出てきます (0 で完全に同時)。
- 取り出し方は、上の辺から先に出て、カバンの口に近いところは細くしぼられたまま曲がって付いてくる (Genie 風)。出きったら一度プルンとゆれます。
- ウィンドウはユーザーの方を向き続けます。置く位置は `slots` (キャラから見た位置) で、1 枚目はカバンのある側、2 枚目は反対側、3 枚目は頭の上。
- 中身はテクスチャ (`Texture`) で渡します。UI を出したい場合は RenderTexture に描いて渡してください。
- ウィンドウを出したまま `hatch.Close()` を呼ぶと、**資料はその場に残して**バイバイして帰ります (企画書 3.5)。カバンにしまってから帰らせたいときは、`hatch.leaveWindowsOnClose` をオフにします。
- 残した資料は自動では消えません。`onWindowsLeft` で GameObject として渡すので、アプリ側で「つかむ・拡大・投げる」を付けてください。次に出す資料も同じ位置に出るので、残っている分と重ならないように、動かすか消してください。Collider は付いていません。消すときは Destroy。
  ```csharp
  hatch.onWindowsLeft += windows => { foreach (var w in windows) AddGrab(w); };
  ```
  帰る前に切り離すなら `bag.ReleaseWindows()` (出しきったものだけ。戻り値が同じ GameObject)。
- 探すときの動き (初期設定 `searchStyle = TouchFront`):
  - 顔をカバンの方へ向ける (下 20°・横 25°)。
  - 右腕をひじを外・上へ張って伸ばし、閉じたカバンの上に手を当てる。
  - 手をカバンに触れたまま、左右にこすってゴソゴソ (体は揺らさない)。フタはこすられて少しカタカタ浮きます。
  - 手の玉はカバンの表面にちょうど触れる位置に置きます (めり込まない・離れない。すき間 0.5mm 前後)。カバンの形は「本体＋閉じたフタを囲む角の丸い箱」と、表面の点 (約 2.5mm おき) で調べています。
  - 届かないときは、腕を最大 3cm まで伸ばします (`reachMaxStretch`)。袖も肩からの距離に応じていっしょに伸びます。
  - 取り出すとき: 手を口の上へ離す → フタを開ける → ウィンドウが出る → フタを閉じる → また手を当てる。フタが開くときに手に当たったら、手は押されてよけます。
  - もう一つの探し方 `AboveMouth`: フタを開けて、口のすぐ上 (約 3.5cm 上・外側へ 3cm) でゴソゴソ (手は当てない)。袖が大きく口が小さいので、袖を細くしないと手は口の中に入れません。
- 袖の当たり判定 (`NspireSleevePhysics`): 袖は細くしません。カバン・フタ・ベルト・服に触れたら、その場で押されて曲がり、めり込みません。
  - 袖の中ほどと袖口に、柔らかい骨の輪が 2 つ (各 8 本) あります。ばね＋慣性で腕についてきて、当たったところだけ押し出されます。
  - 当たりを調べる点は、袖に 400 点と付け根に 48 点。形は簡単なものに置きかえています:
    - カバン: 箱 1 つ
    - フタ: うすい板 5 枚 (天板＋まわり 4 枚の壁)
    - ベルト: 細い円柱 58 点のつながり
    - 服: 高さ×角度の半径の表
    - 頭: だ円体 1 つ
  - 袖を曲げるだけで押し出しきれない分は、次のように逃がします:
    - 手を伸ばしているとき: 袖を押し出す向きへ手を少し動かす
    - カバンに手を当てているとき: 手は動かさず、ひじを回して袖を逃がす
    - 袖の付け根が当たったとき、または手を伸ばしていないとき: 腕ごと少し押し返す (最大 20°)
    - 押し返しがなくなれば、元の位置へゆっくり戻ります。
  - 確認: 出てくる・探す・取り出す・しまう・帰るの各場面で、袖・手とカバン・フタ・ベルト・頭の重なりは 0 でした (Blender で三角形どうしの交差を数えて確認)。袖の付け根と服の継ぎ目は、元のモデルどおり少し重なっています (静止時と同じ)。
- フタは 108° まで開きます (約 118° をこえると服に当たります)。顔の向きは 下 20°・横 25° まで (これ以上だとベルトや胸のマークに当たります)。
- 主な調整項目:
  - `emergeTime` (1.1 秒, 出てくる時間) / `retractTime` (0.7 秒)
  - `searchStyle` (探し方: TouchFront / AboveMouth)
  - `touchPoint` (手を当てる場所の目安: カバンの中心から 外側 1.2cm / 上 5cm / 前 1cm。いちばん近い表面に触れる) / `touchPole` (ひじを張る向き)
  - `inBagOffset` / `inBagSideOffset` (AboveMouth でゴソゴソする位置。TouchFront ではフタを開けるときに手を離しておく位置)
  - `rummageSide` / `rummageDepth` (ゴソゴソの幅 左右 / 上下)
  - キャラ側の `reachMaxStretch` (届かないときに腕を伸ばしてよい長さ, 3cm)
  - `flapOpenAngle` (フタの開く角度)
  - キャラ側の `headLookPitch` / `headLookYaw` (のぞきこむ角度)
  - キャラ側の `sleeveContactLift` / `sleeveContactRelax` / `sleeveArmPushMax` (当たったときに手・腕を引く量 / 戻る速さ / 腕を押し返す角度の上限)
  - `NspireSleevePhysics` の `stiffness` / `damping` / `maxOffset` (袖の戻る強さ / ゆれ / 曲がれる最大 3cm)
  - `touchPoint` や `touchPole` を大きく変えると、腕が面に斜めに近づいて袖口が面をこすり、袖が逃げきれないことがあります (袖口は手の玉より 8mm ほど広いため)。変えたら確認してください。
- デモでは仮の板 3 枚 (`Demo/Nspire_DemoWindow_1〜3.png`) を、出てくる → ゴソゴソ → 3 枚まとめて 1 回で取り出す → しまう → バイバイして帰る、の順にくり返します。

## 調整できる主な値 (Inspector)

| コンポーネント | 項目 | 初期値 | 内容 |
|---|---|---|---|
| NspireHatch | `hoverHeight` | 0.295 | 床・机でしっぽの先が浮く高さ (m) (Blender の配置どおり) |
| | `wallHoverDistance` | 0.17 | 壁から前に出る距離 (m) |
| | `lidOpenAngle` | 100 | フタの開く角度 |
| | `lidOpenTime` | 0.3 | フタがパカっと開く時間 (秒) |
| | `riseDelay` / `riseTime` | 1.0 / 1.3 | 開き始めから出始めるまで (= 開ききって 0.7 秒待つ) / 出てくる時間 |
| | `sinkTime` / `lidCloseDelay` | 1.3 / 1.8 | 沈む時間 / 帰り始めからフタが閉じ始めるまで (= 見えなくなって 0.5 秒待つ) |
| | `vanishDepth` / `pitDepth` | 0.56 / 0.6 | 帰るとき、さらに奥へ沈む距離 / 穴の深さ (m)。頭まで穴の底の奥に隠れる。片方だけ小さくすると頭が見える |
| | `expressionOnOpen` | Maru | 出てくるときの表情 |
| | `waveBeforeClose` / `expressionOnClose` / `waveDuration` | on / Nikkori / 2.2 | 帰る前に笑顔で左手バイバイ / その表情 / 秒数 |
| | `maskSize` | 1.4 | 穴のまわりで平面の下を隠す範囲 (m)。平面が狭いときは小さく |
| NspireCharacter | `floatAmplitude` / `floatPeriod` | 0.008 / 2.6 | 浮遊の上下幅 (m) と周期 (秒) |
| | `tailSwingAngle` / `tailPeriod` | 14 / 1.9 | しっぽのふよふよの振れ幅 (度) と周期 (秒) |
| | `tailInertia` | 160 | 動いたときにしっぽが遅れてなびく強さ |
| | `armRestLowerAngle` / `armRestForwardAngle` | 6 / 3 | 普段の腕の位置: 下ろす角度 (6° で袖がスカートにぎりぎり触れる) / 少し前に寄せる角度 |
| | `armMaxLowerAngle` | 6 | 腕をこれ以上下ろさない (大きくすると袖がめり込む) |
| | `armMaxLowerAngleBagSide` | 2 | カバン側 (右) の腕はこれ以上下ろさない (大きくすると袖がベルトに当たる) |
| | `headLookPitch` / `headLookYaw` | 20 / 25 | カバンを探すときに顔を下 / カバンの方へ向ける角度 |
| | `armSwingAngle` / `armFrontBackAngle` / `armPeriod` | 7 / 4 / 3.6 | 腕のぶらぶら: 上下 (度) / 前後 (度) / 周期 (秒) |
| | `armPhaseOffset` | 0.2 | 左右のずれ (0 = 同時, 0.5 = 交互) |
| | `handLag` / `handSwingAngle` | 0.12 / 4 | 手が腕から遅れてぶらんとする強さ / 手のゆれ (度) |
| | `waveRaiseAngle` / `waveHandAngle` / `waveFrequency` | 100 / 35 / 1.6 | バイバイ: 左腕を上げる角度 / 手をふる角度 / 1秒にふる回数 |
| | `thinkHeadPitch` / `thinkHeadTilt` | 17 / 6 | 考えるしぐさ: 顔を下に向ける角度 / 首をかしげる角度 |
| | `thinkBodyLean` / `thinkNodAngle` / `thinkPeriod` | 6 / 3 / 5 | 体を前にかたむける角度 / 小さくうなずく角度 / かしげ直す周期 (秒) |
| | `lookAtUser` / `turnSpeed` | on / 160 | ユーザーの方を向く / 向き直る速さ (度/秒) |

再生中は、`NspireHatch` の Inspector に「出てくる / 帰る」「まる目 / にっこり / ぎゅっ」のボタンが出ます。

## 軽さ
- キャラ: 体 約 2.8 万 + 目 (表示中の1つ) 約 0.3 万 三角形。体のスキンは 4 ボーン影響 (袖の柔らかい骨のため)、目は 2 ボーン。骨は 32 本 (Body, Tail_1〜3, Arm_L/R, Hand_L/R, HandBall_L/R, Head, BagFlap, BagMouth, 向きの目印 BagFlapAxis / BagFront, 袖の柔らかい骨 SleeveSoft_R_0〜15)
- 袖の当たり判定: 布のシミュレーションやメッシュの細分化はしていません。動くのは骨 16 本の位置だけで、当たりは簡単な形 (箱・板・円柱・半径の表) と点 448 個で調べます。配列は最初に用意し、毎フレームの新しいメモリ確保はしていません。
  - 1 フレームの計算時間: Editor (Mono・デバッグ) で、カバンを探している間 (いちばん重い場面) の平均 約 0.9ms。形の近く (6mm 以内) にある点だけを繰り返し調べ、動きが止まったら打ち切ります。実機の IL2CPP リリースビルドでは数分の 1 になる見込みです (実機ではまだ測っていません)。
  - 重いと感じたら、`NspireSleevePhysics` の `iterations` を 4 → 2 に下げるか、`simulate` を切ってください (切ると袖は当たり判定なしで腕についてくるだけになります)。
- 描画: 体 1 メッシュ (マテリアル 10) + 目 1 メッシュ + フタ + 穴 2 枚

## Blender で直したとき
**今のデザイナーの .blend (`spireChara_表情反映済み.blend`) には、見本のカバン (Cube.033 など) と床のフタがもう入っていないので、下の `export_unity.py` は使えません。** リボンと紐を直したときは、かわりに:
`Blender -b <デザイナーの.blend> --python Source~/update_outfit.py -- Source~/Nspire_Unity.blend Models <出力フォルダ>`
(リボンを .blend から読み、紐を通し直して、ほかは前のモデルのまま書き出す。紐と服・袖・頭・フタの重なりの数も表示する)。できた `Nspire_Character.fbx` / `dims.json` で `Models/` を、`Nspire_Unity.blend` で `Source~/` を置き換えて、下の 3 をする。

カバンやフタの見本が入った .blend から全部作り直すとき:
1. 直した `.blend` で `Source~/export_unity.py` を実行する
   `Blender -b <file.blend> --python export_unity.py -- <出力フォルダ> <確認用.blend>`
   (表情 3 体のコレクション名 `nspire_表情1_まる目` など、新しいカバン `Cube.033` (本体) / `Cube.034` (フタ) / `バッグ_留め具.006` と配置の目安 `Cube.038`、穴のフタ `Cube.029`・床 `Cube.028` を前提にしています。
   カバンの組み立てとベルトの通し方は `Source~/newbag.py`。ベルトは体・服・頭・フタ・袖に当たらないように通しています)
2. できた `Nspire_Character.fbx` / `Nspire_HatchLid.fbx` / `materials.json` / `dims.json` で `Models/` を置き換える
3. Unity で **Tools > !nspire > Rebuild Character Assets** を実行 (マテリアル・プレハブ・デモが作り直される)

## 確認したこと / していないこと
- 確認済み: Unity 6000.3.30f1 + URP 17.3 でのコンパイル、プレハブ生成、描画
  (机の穴から出てくる途中・出きった状態・帰る途中・3 つの表情・壁に置いた場合を画像で確認)
- 考えるしぐさ: 袖・手・カバン・フタ・ベルトと頭の重なりは 0 (Blender で確認)。会話 → 考える → 返事 → 資料を出す → 帰る / 資料を残して帰る、の流れは Unity の再生で確認
- 触る動き: 仮の手を動かして、撫でる・押す・引っ張る (頭・手・しっぽ)・離す を Unity の再生で確認。手を引っ張った 6 つの姿勢で、袖・手とカバン・フタ・紐・頭の重なりは 0。さらに XR Hands に仮の手を流して、実機と同じ道 (XR Hands → `NspireXRHandsTouch` → `NspireTouch`) でも確認 (2mm のふるえと、0.25 秒の見失い 15 回を混ぜても、全部の動作が反応し、つまんだ手は外れない)。**PICO 実機の本物の手ではまだ試していない**
- みんなにバイバイ: 床に置いた状態で、出ているとき・のぞいているときの両方から確認。壁・資料を出しているときは未確認
- 呼ぶ動き: 床に置いた状態で確認。壁に置いたときの「！」は未確認
- **未確認: PICO 4 Ultra 実機**での表示 (シングルパスのステレオ描画、パススルーと穴のマスクの重なり)
- 入っていないもの: 平面検出との接続、ノックでの呼び出し、ヒントのテキスト表示 (ウィンドウの中身はテクスチャで渡す) (アプリ側で `Open` / `Close` / `onOpened` を使って接続する)

## AIチャットのウィンドウ (`Runtime/Chat/`, アセンブリ `Nspire.Chat`)

キャラと話すときの「AIチャット」ウィンドウ。見た目は起動時にコードで組み立てるので、プレハブ・画像・フォントファイルは不要です。
依存は TextMesh Pro / uGUI / `Nspire.Character` だけ (XR・PICO・アプリ側のコードには依存しません)。TMP の全体設定 (日本語フォールバック) も変えません。

| ファイル | 内容 |
|---|---|
| `NspireChatWindow.cs` | ウィンドウ本体 (紺のタイトルバー・×・吹き出し・入力欄・マイク) |
| `NspireStreamingText.cs` | 返事の出し方: 文字が前から順に、うすい灰色からふわっと濃くなりながら流れる |
| `NspireChatSession.cs` | ウィンドウ・返事・キャラをつなぐ (考え中は下を向いて考える → 返事が出はじめたらにっこり → 資料があればカバンから出す) |
| `NspireChatBackend.cs` | 返事を作るところの土台 (差し替え用) |
| `NspireOfflineChatBackend.cs` | 例文で返事をする (今はこれだけ。AI にはつないでいない) |

### 本番シーンへの入れ方
1. 空の GameObject に `NspireChatWindow` を付ける (ワールド空間の Canvas になる。幅 約 44cm)。
   XR で操作するなら、`addGraphicRaycaster` を切って、アプリで使っている Raycaster (`TrackedDeviceGraphicRaycaster` など) を同じ GameObject に付ける。
2. 別の GameObject に `NspireOfflineChatBackend` と `NspireChatSession` を付け、Session の `window` / `backend` / `character` (キャラ) / `hatch` を入れる。
3. 開く・閉じる・置く位置はアプリ側で: `window.Open()` / `window.Close()`、Transform を動かす (表は -Z 側)。

```csharp
window.submitted   += text => ...;  // 入力欄で決定 (Session が自動でつないでいる)
window.micPressed  += () => voiceInput.Toggle(session.Send);  // アプリの音声入力につなぐ例
window.closePressed += () => hatch.Close();
session.Send("スライドの見出しどうしよう");   // コードから送る
session.ResetConversation();                // 最初の「大丈夫？いつでも相談のるよ！」に戻す
```

- 最初の文は `window.emptyMessage`。キャラが `hatch.Peek()` でのぞいているときに話しかけると、Session が `hatch.Open()` を呼んで全部出てきてもらい、出きってから下を向いて考えます。
- のぞく姿勢の調整: `NspireHatch` の `peekLidAngle` (フタの角度) / `peekAmount` (出る量)、`NspireCharacter` の `peekArmRaise` / `peekArmForward` (手をふちにかける腕の角度)。

- 資料の置き場所は Session の `materialSlots` (チャットと重ならないように、ユーザーから見て左と上)、ゴソゴソの長さは `materialSearchSeconds` (2.4 秒)。
- 自作の Backend からは、`SendMaterials(texture, ...)` を呼ぶだけで資料を見せられます (検索が返事より遅く終わっても大丈夫)。
- 本物の AI につなぐときは、`NspireChatBackend` を継承したクラスを作り (`Send` で届いた文字を `onDelta`、終わりに `onDone(null)`)、Session の `backend` に入れる。ウィンドウ側は変えなくてよい。
- 日本語は端末のフォント (PICO: Noto Sans CJK) から作る。決まったフォントを使うなら `fontOverride` に TMP フォントを入れる。
- デモ (`!nspire_Unity/NspireChatDemo/`, 本番には持っていかない) は、起動 → 目の前に穴 → キャラが顔だけのぞかせる → 横にチャット → 話しかけると全部出てくる、× で帰る、穴をつまむとまたのぞく。マイクのボタンは例の質問を送る。
  APK は Tools > !nspire > Chat Demo > Build APK (ビルドの間だけパッケージ名を `com.nspire.chatdemo` にするので、本来のアプリを上書きしない)。
