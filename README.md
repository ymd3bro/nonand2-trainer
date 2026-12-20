# nonand2 Plus 17 Trainer

**日本語** ｜ [English](README.en.md)

**[ダウンロード](../../releases/latest)** ｜ [入れ方](#入れ方) ｜ [使い方](#使い方) ｜ [ゲームの Steam ページ](https://store.steampowered.com/app/3942480/)

**English:** Unofficial trainer with 17 functions (a control window plus a BepInEx 6 plugin) for the single-player Steam game *The NOexistenceN of Morphean Paradox : The Forest of Silver Shallots* (不/存在的逐梦者：银葱之森, app ID 3942480). The trainer window can be switched to English. See [README.en.md](README.en.md).

『存在/しない逐夢者：銀葱の森』用のシングルプレイ向けチートトレーナーです。

- `nonand2_Trainer.exe` … チートの操作画面（どこに置いても動きます）
- `Nonand2TrainerBridge.dll` … ゲーム内で実際に効果を出す BepInEx プラグイン

2 つは共有メモリで連携します。

非公式のツールです。ゲームの開発元・販売元とは関係ありません。

## スクリーンショット

![戦闘タブ](docs/combat.png)

| 探索・日常 | 通貨・育成 | 設定 |
| --- | --- | --- |
| [![探索・日常タブ](docs/explore.png)](docs/explore.png) | [![通貨・育成タブ](docs/growth.png)](docs/growth.png) | [![設定タブ](docs/settings.png)](docs/settings.png) |

画面は v1.1.1 です。金貨などの数値は、表示例として入れたものです。英語の画面は [README.en.md](README.en.md#screenshots) にあります。

## ダウンロード

ビルド済みファイルは [Releases](../../releases/latest) の `nonand2-trainer-*.zip` です。

## 入れ方

**必要なもの**

| 必要なもの | ダウンロード |
| --- | --- |
| ゲーム本体（Steam 版） | [Steam ストアページ](https://store.steampowered.com/app/3942480/) |
| BepInEx 6（IL2CPP / Windows x64 版） | [BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793+dbc82f0.zip](https://builds.bepinex.dev/projects/bepinex_be/793/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793%2Bdbc82f0.zip)（直接ダウンロード、約 34 MB） |
| このトレーナー | [Releases](https://github.com/ymd3bro/nonand2-trainer/releases/latest) の `nonand2-trainer-*.zip` |

BepInEx のほかのビルドは[公式の一覧](https://builds.bepinex.dev/projects/bepinex_be)にあります（`BepInEx-Unity.IL2CPP-win-x64-` で始まる zip を選びます）。
開発時の環境は BepInEx 6.0.0-be.793、Unity 2022.3.62f2 です。

1. ゲームフォルダに BepInEx 6 (IL2CPP 版) を導入し、一度ゲームを起動して終了する。
2. `Nonand2TrainerBridge.dll` を `<ゲームフォルダ>\BepInEx\plugins\` に置く。
3. `nonand2_Trainer.exe` を好きな場所に置く（ゲームフォルダでも構いません）。

外すときは、この 2 つのファイルを削除します（`nonand2_Trainer.lang` があれば、それも削除します）。

### 起動時に出る黒い画面（BepInEx のコンソール）を消す

BepInEx を入れると、ゲームの起動時に、ログを表示する黒い画面（コンソール）が一緒に開きます。出したくないときは、
`<ゲームフォルダ>\BepInEx\config\BepInEx.cfg` をメモ帳で開き、`[Logging.Console]` の `Enabled` を `false` にします。

```ini
[Logging.Console]
Enabled = false
```

- コンソールを消しても、ログは `<ゲームフォルダ>\BepInEx\LogOutput.log` に残ります。
- `BepInEx.cfg` は、BepInEx を入れてゲームを一度起動すると作られます。BepInEx を入れ直すと、この設定は元（表示する）に戻ります。
- コンソールに赤い字で出る `A scripted object ... has a different serialization layout when loading` は、ゲーム自身が毎回出しているもので、MOD とは関係ありません。

## 使い方

1. `nonand2_Trainer.exe` を起動します（ゲームの起動前・起動後のどちらでも構いません）。
2. 上の表示が「接続済み」になると、現在の金貨・黒晶・名声・体力が表示され、すべての機能が使えます。
   「DLLが入っていません」と出るときは、上の「入れ方」の 2 を行ってから、ゲームを起動し直してください。
3. 左のタブ（戦闘／探索・日常／通貨・育成）を選んで項目をクリックするか、ゲーム中に下のホットキーを押します。

- ホットキーは、ゲームかトレーナーの画面が前面にあるときだけ反応します。
- トレーナーをクリックしている間も、ゲームは裏で動き続け、押した内容はすぐに反映されます（プラグインを入れている間は、ほかの画面に切り替えてもゲームは止まりません）。
- **Insert** キーで、トレーナーをゲームの手前に表示／最小化できます。排他フルスクリーンのゲームの上には表示できません。
- テンキーのない PC では、「設定」タブの「ノートPC」を選ぶと `Alt+数字` / `Ctrl+数字` に切り替わります。
- ゲームの起動前（またはセーブデータを読み込む前）に押した即時実行の機能は「予約」され、
  セーブデータを読み込んだあとに自動で反映されます。
- トレーナーを閉じると、スイッチはすべて OFF に戻ります。
- 画面の言語は、「設定」タブの **「日本語」／「English」** で切り替わります。
  選んだ言語と、ウィンドウの不透明度・アクセントカラーは、exe と同じフォルダの `nonand2_Trainer.lang` に保存されます。
  選ぶ前は、Windows の地域か表示言語が日本語なら日本語、それ以外は英語で表示します。

## 機能一覧（17 機能）

### スイッチ（ON / OFF）

| テンキー | ノートPC | 機能 |
| --- | --- | --- |
| Num 1 | Alt+1 | 無敵モード（味方の HP ダメージ・罠ダメージを無効化） |
| Num 2 | Alt+2 | 一撃必殺（敵への攻撃が 9,999,999 ダメージ） |
| Num 3 | Alt+3 | SAN 値 無限（SAN 消費ゼロ・SAN ダメージ無効） |
| Num 4 | Alt+4 | スキルクールダウンなし |
| Num 5 | Alt+5 | 探索チーム体力 無限 |
| Num 6 | Alt+6 | 行動体力（時間帯スタミナ）無限 |
| Num 7 | Alt+7 | アイテム・天賦素材 消費なし |
| Num 8 | Alt+8 | 料理ルーレット 常に大成功 |
| Ctrl+Num 7 | Ctrl+7 | ゲーム速度を変更（1.5 / 2.0 / 2.5 / 3.0 / 4.0 倍） |

### 即時実行

| テンキー | ノートPC | 機能 |
| --- | --- | --- |
| Num 9 | Alt+9 | 金貨を追加（金額は画面で変更可、初期値 999,999） |
| Num 0 | Alt+0 | 全仲間の好感度 MAX |
| Ctrl+Num 1 | Ctrl+1 | 黒晶 +99,999 |
| Ctrl+Num 2 | Ctrl+2 | 名声 +10,000 |
| Ctrl+Num 3 | Ctrl+3 | 全キャラ経験値 +50,000 |
| Ctrl+Num 4 | Ctrl+4 | 全キャラ割り振りポイント +99 |
| Ctrl+Num 5 | Ctrl+5 | 全員の全基礎ステータス +50 |
| Ctrl+Num 6 | Ctrl+6 | 戦闘に即時勝利 |

## 画面について

- 上と左側の画像は、この PC の Steam がライブラリ表示用に保存している画像を起動時に読み込みます
  （exe には画像は含まれていません）。見つからない場合は、画像なしで表示します。
  exe と同じフォルダに `trainer_cover.png`（または `.jpg`）を置くと、左側の画像はそちらを使います。
- 右上の「∧」を押すと、タイトルの行だけに折りたためます。
- タブの横の数字は、そのタブで ON になっているスイッチの数です。
- 表示倍率（100% / 150% など）に合わせて画面全体が拡大されます。

## 注意

- 最近の修正（SAN 消費スキル使用時に落ちる問題への対処、全基礎ステータス +50 の修正、予約機能）は、
  ゲームを起動しての動作確認がまだ十分ではありません。
- 不具合があれば `<ゲームフォルダ>\BepInEx\LogOutput.log` と `ErrorLog.log` の該当行を添えて [Issues](../../issues) で教えてください。
- シングルプレイ用です。使用は自己責任で、セーブデータのバックアップをおすすめします。
- ゲームのアップデートで動かなくなることがあります。
- このリポジトリには、ゲームのファイルや BepInEx 本体は含まれていません。
  スクリーンショットに写っているゲームの絵の権利は、ゲームの権利者にあります（MIT License の対象外です）。

## ビルド

Windows 付属の C# コンパイラ（.NET Framework 4）だけでビルドできます。SDK は不要です。

```powershell
.\build.ps1 -GameDir 'D:\SteamLibrary\steamapps\common\nonand2'
```

`-GameDir` には BepInEx を導入済みのゲームフォルダを指定します。成果物は `build\` に出ます。
exe のアイコンは `trainer_icon.ico`（このトレーナー用に描いたもの）です。変えたい場合は、差し替えてからビルドします。

## 更新履歴

- **1.1.1** … 「戦闘に即時勝利」を、ゲーム本来の終了処理まで行うように直しました（戦闘中だけ実行され、予約はされません）。ゲームに DLL が入っていないときは、トレーナーに「DLLが入っていません」と表示します。
- **1.1.0** … 操作画面のデザインを新しくしました（タブ、ゲームの値の表示、実行ログ、不透明度、アクセントカラー、Insert キー）。トレーナーの操作がゲームにすぐ反映されるようにしました。exe とプラグイン（DLL）の両方を差し替えてください。
- **1.0.0** … 最初の公開版（17 機能、日本語／英語の操作画面）。

いまの番号は 2026-12-20 に付け直したものです。1.0.0 は、それまで 1.0.0 と 1.1.0（英語表示の追加）として、1.1.0 は、途中まで 1.2.0 として公開していた版にあたります。

最初の版は nonand2-mods リポジトリ（~~[https://github.com/ymd3bro/nonand2-mods](https://github.com/ymd3bro/nonand2-mods)~~）の `trainer` フォルダで公開していました。

> 取り消し線を引いた URL は、リポジトリが削除されたため現在は使えません。開いても「404 Not Found」になり、当時のファイルやリリースも見られなくなっています。この MOD は、いまご覧のリポジトリで公開を続けています。

## 関連

同じゲーム用の MOD です。それぞれ独立していて、片方だけでも使えます。

- [nonand2-dialog-keys](https://github.com/ymd3bro/nonand2-dialog-keys) … 会話の選択肢を数字キーで選ぶ、キー設定、敵レベルや依頼の推奨Lv の表示などのプラグイン
- [nonand2-jp-patch](https://github.com/ymd3bro/nonand2-jp-patch) … 非公式の日本語化パッチ
- [nonand2-inflation](https://github.com/ymd3bro/nonand2-inflation) … HP やダメージをレベルに応じてインフレさせる MOD（試作版）
- [nonand2-portraits](https://github.com/ymd3bro/nonand2-portraits) … 会話の立ち絵を自分で用意した画像に差し替える MOD（試作版）

## ライセンス

[MIT License](LICENSE)
