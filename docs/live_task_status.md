# FastCopyGUI 1.0.0 の検証記録

[Windows 用の単体 EXE](../dist/FastCopyGUI.exe) はローカルでの機能・統合・独立検証に合格。対象は FC1 r1（大計画 1/1）/ M1（中計画 1/1）/ T1（小計画＝タスク 1/1）。実装と検証が完了したタスクは 1/1。利用者自身の評価や他の環境での適合性は含めない。

配布用 EXE の SHA-256 は E95EB8992DC5BA44225E9BC82950B9A1E5DE1C8622ED0010D9489C8925B706CA。RC3 のビルドは警告・エラーとも 0 件。大量試験込み 34 件、入力・表示 12 件、配布物の操作 15 件、実ごみ箱からの復元 2 項目を確認。失敗した実験を含む記録は [実行履歴](task_progress.jsonl) と [検査結果](../artifacts/acceptance/FC1/M1/T1/) に保管。旧版の試験と今回の結果は分けて扱う。

親担当が計画・実装・自己検査・修復・ローカル確定を順次担当した。別担当 planner が要件を確認し、別担当 safety_review が独立再検査 V4 で合格と判定した。検査の条件は [T1](plans/FC1/tasks/T1.md) に記載。外部公開と定期実行は行わない。

## 配布版での検証

2026-12-15、Windows 10 x64（ビルド 19045）の通常権限、画面倍率 150% で確認。[実行ファイル](../dist/FastCopyGUI.exe) は 71,753,958 バイトの単体配布版。ログ・画面画像と実行ファイルはこの PC の作業フォルダーに保存し、Git の対象外とした。

| 操作・試験 | 確認結果 | 実行記録 |
| --- | --- | --- |
| `dotnet build FastCopyGUI.sln -c Release` と `.\build.ps1` | 警告 0、エラー 0。win-x64、ランタイム同梱、配布先のファイル 1 個 | [ビルド](../artifacts/acceptance/FC1/M1/T1/rc3-build.txt) ・ [発行](../artifacts/acceptance/FC1/M1/T1/rc3-publish.txt) |
| `Checks.exe --large` | 34/34。通常試験 30 件を含む。配布時の Transfer.dll を別の試験ディレクトリに複製して実行 | [対象版](../artifacts/acceptance/FC1/M1/T1/rc3-engine-id.txt) ・ [実行結果](../artifacts/acceptance/FC1/M1/T1/rc3-large.txt) |
| `Inputs.exe` | 12/12。WPF のドロップ、貼り付け、重複排除、1 万パスの追加と画面更新、CSV、選択可能になる順序、暫定予測と確定後の表示 | [実行結果](../artifacts/acceptance/FC1/M1/T1/rc3-inputs.txt) |
| `Desktop.exe all cross` | 15/15。単体 EXE を UI Automation で起動し、混在入力、3 操作、確認、失敗処理、再開と中止を実ファイルと比較。別ドライブ試験は環境変数 FASTCOPY_TEST_VOLUME で D ドライブを指定 | [実行結果](../artifacts/acceptance/FC1/M1/T1/rc3-desktop.txt) ・ [画面](../artifacts/acceptance/FC1/M1/T1/rc3-images/) |
| `tests\Check-Recovery.ps1` に上記の実行記録を指定 | 単独ファイルとフォルダーを同時にごみ箱へ移した後、両方を元の場所に復元して内容を照合 | [復元結果](../artifacts/acceptance/FC1/M1/T1/rc3-recovery.txt) |

## 事前計算を待たないことの確認

作業用のフォルダー内に小さな実ファイルを操作ごとに 10,000 件作成した。エンジンの処理開始要求からの計測で、アプリの起動、入力、確認ダイアログ、試験データ作成や照合は含めていない。移動では既存フォルダーへまとめる条件を作り、フォルダー名の変更 1 回で済む経路を除いた。

| 操作 | 先頭ファイルの処理開始 | 先頭ファイルの完了 | 探索完了を観測 | 全処理の完了 |
| --- | ---: | ---: | ---: | ---: |
| コピー | 7 ms | 11 ms | 51 ms | 30.181 秒 |
| 同一ドライブへの移動 | 7 ms | 7 ms | 47 ms | 7.114 秒 |
| 完全削除 | 27 ms | 27 ms | 88 ms | 4.383 秒 |

3 操作とも先頭ファイルの開始時と完了時に探索完了フラグが未設定だった。別の試験では 40 件のうち 5 件で探索だけを意図的に止め、5 件の実処理と残り 35 件の保持を照合してから探索を再開した。実測は 1 回分で、ドライブや負荷で変動する。エクスプローラーや PowerShell との速度比較は行っていない。

## 画面で確認した例

- [混在選択](../artifacts/acceptance/FC1/M1/T1/rc3-images/desktop-ready.png) ・ [進捗と完了予定](../artifacts/acceptance/FC1/M1/T1/rc3-images/desktop-progress.png) ・ [小さいウィンドウの失敗一覧](../artifacts/acceptance/FC1/M1/T1/rc3-images/desktop-failure-small.png)
- [ごみ箱へ移す確認](../artifacts/acceptance/FC1/M1/T1/rc3-images/desktop-recycle-confirm.png) ・ [完全削除の警告](../artifacts/acceptance/FC1/M1/T1/rc3-images/desktop-delete-confirm.png) ・ [差し替え時の保留](../artifacts/acceptance/FC1/M1/T1/rc3-images/desktop-replaced-source.png)
- [宛先の衝突](../artifacts/acceptance/FC1/M1/T1/rc3-images/desktop-blocked.png) ・ [中止した再試行の残り](../artifacts/acceptance/FC1/M1/T1/rc3-images/desktop-cancelled-retry.png)。2,400 件を再試行し、128 件が済んだ時点で中止した。残り 2,272 件だけをやり直し、既存の 2,400 件と追加の 2,400 件の名前・中身を照合した。

## 独立再検査

旧版での移動先の重複、削除対象の差し替え、選択順による無駄な探索と理由の表示不足を再現してから修正した。V4 の判定は 13 件の画面操作、17 項目の独自検査、4 項目の独自の画面検査で合格。大量試験、ドライブ間移動、ごみ箱からの復元については実装担当の試験記録を照合した。

別担当が [対象のバージョン](../artifacts/acceptance/FC1/M1/T1/independent-safety/V4/Versions.txt) を照合し、[配布 EXE のローカル操作 13 件](../artifacts/acceptance/FC1/M1/T1/independent-safety/V4/Desktop.txt) を同じ PC で再実行した。これは上の 15 件のうち実ごみ箱と別ドライブを除いた範囲で、合計には加算していない。

[独自の検査](../artifacts/acceptance/FC1/M1/T1/independent-safety/V4/ProbeV4.txt) では、明示的に選んだフォルダーの宛先に同名のファイルがあるとき、コピーと移動のどちらでも、先頭と後順ともに対象内の探索が 0 回だった。正常な対照では 4 回を観測した。[独自の画面操作](../artifacts/acceptance/FC1/M1/T1/independent-safety/V4/GUIRootNested.txt) では、[中身を調べなかったとき](../artifacts/acceptance/FC1/M1/T1/independent-safety/V4/GUI-071358be/first-conflict.png) と [すでに検出した子の件数が分かるとき](../artifacts/acceptance/FC1/M1/T1/independent-safety/V4/GUI-071358be/nested-conflict.png) で理由の表示を比較し、どちらも再試行で階層を保って転送できた。

## 検査範囲

テストには新規の合成データを使用。C ドライブと D ドライブの固定 NTFS 間では約 4 MiB のファイルを往復させ、内容と追加データストリームを比較した。実ごみ箱では固有名と元の場所が両方一致する項目だけを復元した。

Windows 11、NAS、外付けドライブ、同期フォルダー、停電時の復旧、利用者自身の操作は未検証。入力検査では Windows のファイル一覧形式や引用符付きパスを WPF に渡した。利用者のクリップボードやマウスを使ったエクスプローラーからの手操作は行っていない。

開発中の旧試験用フォルダー 7 個をまとめて削除するコマンドは、開発環境の自動承認審査がポリシー上の理由で拒否した。旧試験の小さな合成データはほかの再現記録とともに作業用の artifacts 内に残した。配布 EXE とソース管理には含めていない。
