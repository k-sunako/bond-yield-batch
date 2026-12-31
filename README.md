# Bond Yield Batch (learning scaffold)

C#/.NET の一回実行バッチで、固定利付債の最終利回り（YTM）を計算し、結果を PostgreSQL に保存する学習用プロジェクトです。ローカル DB は Docker Compose で起動します。

> これは債券計算とバッチ構造を学ぶための小さな実験です。銀行・顧客・本番業務とは無関係なサンプル値だけを使います。AWS リソースや認証情報は使いません。

## 今回の範囲

- 参考資料: 『Pythonで学ぶ債券・金利デリバティブ QuantLib-Python入門』第4章 §§4.2.3–4.2.4。式と数値例を学習用に再現しています。書籍の本文・図版・スキャンはリポジトリに含めていません。
- 入力は「決済日、クリーン価格、債券条件、明示的な将来キャッシュフロー」。出力に YTM、経過利息、ダーティー価格、再価格評価残差を保存。
- 利回りは価格方程式を二分法で解く。書籍の説明する数値的求解を、学習用に依存ライブラリなしで実装。
- PostgreSQL の pending request を一度だけ処理し、成功結果または失敗状態を記録する one-shot batch。
- Local PostgreSQL は AWS Aurora PostgreSQL の完全な代替ではありません。エンジン差、拡張、パラメータ、可用性、権限・セキュリティ、運用は別途確認が必要です。

## アーキテクチャ

README が GitHub 上で直接表示される Markdown のため、図のソースも同じファイルで管理できる Mermaid を採用しています。

```mermaid
flowchart LR
    source["C#アプリのソース<br/>net10.0 · Npgsql 10"] --> dockerfile["Dockerfile<br/>.NET 10 SDK: restore + publish"]
    dockerfile --> image["バッチ実行イメージ<br/>.NET 10 Runtime<br/>BondYieldBatch.dll"]

    compose["docker-compose.yml<br/>サービス · 環境変数 · healthcheck · volume"]
    overlay["docker-compose.toxiproxy.yml<br/>遅延試験用オプション"]
    host["開発ホスト<br/>curl → 127.0.0.1:8474"]

    subgraph batch["バッチコンテナ · one-shot"]
        direction TB
        program["Program.cs<br/>接続文字列を読む"]
        dataSource["NpgsqlDataSource"]
        runner["BondYieldBatchRunner<br/>pendingを取得 · 順次処理"]
        repository["PostgresYieldRepository<br/>ADO.NET / SQL"]
        calculator["BondYieldCalculator<br/>経過利息 · ダーティー価格<br/>二分法でYTM"]
        output["標準出力/標準エラー・終了コード<br/>0: 成功/対象なし · 1: request失敗<br/>2: 接続文字列なし"]

        program --> dataSource
        program --> runner
        dataSource --> repository
        runner -->|pending取得 · 入力読込 · 結果保存/失敗記録| repository
        runner -->|計算入力| calculator
        calculator -->|YTM · 価格 · 残差| runner
        runner --> output
    end

    subgraph database["PostgreSQLコンテナ"]
        direction TB
        pg[("PostgreSQL 17<br/>bonds · bond_cashflows<br/>yield_requests · yield_results<br/>synthetic_yield_targets (任意)<br/>host port 127.0.0.1:5432")]
        volume[("名前付きvolume<br/>postgres_data")]
        pg -->|永続化ファイル| volume
    end

    seed["初期schema/seed SQL<br/>db/001_schema_and_seed.sql<br/>読み取り専用mount"]
    synthetic["合成データ生成SQL<br/>db/002_generate_synthetic_data.sql"]
    cleanup["合成run削除SQL<br/>db/003_cleanup_synthetic_data.sql"]
    toxiproxy["Toxiproxy 2.12.0<br/>listen :8666 → db:5432"]
    tests["xUnitテスト<br/>dotnet test"]

    compose -->|--build時にイメージをbuild| dockerfile
    image --> program
    compose -->|環境設定を渡してバッチを起動| program
    compose -->|DBとvolumeを起動| pg
    overlay -.->|DB接続先を上書き| program
    seed -->|空volumeの初回のみ| pg
    synthetic -.->|psqlで合成requestと正解YTMを追加| pg
    cleanup -.->|psqlで指定runを削除| pg
    repository -->|通常: Host=db:5432| pg
    repository -.->|overlay時: Host=toxiproxy:8666| toxiproxy
    toxiproxy -->|upstream db:5432| pg
    host -->|制御API| toxiproxy
    tests -.->|計算器のunit test| calculator
```

通常はバッチから PostgreSQL へ直接接続します。遅延試験用オーバーレイを加えた場合だけ、バッチの接続先が Toxiproxy に切り替わります。成功時は `yield_results` の UPSERT と request の `completed` 更新を同一トランザクションで保存し、計算に失敗した request は `failed` とエラー内容を記録します。初期 seed SQL は空のDB volumeの初回起動時だけ実行されます。合成データ用SQLとToxiproxyは任意の学習・試験用コンポーネントです。

## 起動

```sh
cd ~/projects/bond-yield-batch
# 任意：ローカル Compose 用の設定を編集する場合
cp .env.example .env
docker compose up --build
```

`db` が healthy になった後にサンプル request を処理し、結果をコンテナログに表示します。PostgreSQL は起動したままなので、もう一度バッチを実行する場合は次を使います。

```sh
docker compose run --rm batch
```

保存結果を確認:

```sh
docker compose exec db psql -U bond_app -d bond_yield -c \
  "SELECT r.request_id, r.status, x.yield_rate, x.accrued_interest_per_100, x.dirty_price_per_100, x.pricing_residual_per_100 FROM yield_requests r LEFT JOIN yield_results x USING (request_id);"
```

初回起動時のサンプル request は処理済みです。価格を変えて再計算する場合は、request を pending に戻してからバッチを再実行します:

```sh
docker compose exec db psql -U bond_app -d bond_yield -c \
  "UPDATE yield_requests SET clean_price_per_100 = 97.00, status = 'pending', error_message = NULL, processed_at = NULL WHERE request_id = 1;"
docker compose run --rm batch
```

停止（データは保持）:

```sh
docker compose down
```

**学習用DBを最初から作り直す場合だけ**、volume 内の PostgreSQL データを消します:

```sh
docker compose down -v
```

`db/001_schema_and_seed.sql` は空の PostgreSQL volume の初回起動時だけ実行されます。既存 volume に対する migration 機構はまだありません。

## テスト

.NET 10 SDK が利用できる環境で:

```sh
dotnet test BondYieldBatch.slnx
```

Docker イメージは .NET 10 SDK/runtime を使ってビルドします。

## 合成データの生成と処理時間の確認

`db/002_generate_synthetic_data.sql` は、指定件数（1〜10,000件）の債券・規則的キャッシュフロー・`pending` request を作ります。既定値は1,000件、乱数seedは `0.42` です。頻度（年1/2/4回）、クーポン率、残存年数、既知の正のYTMをseed付きでランダム生成し、そのYTMからクリーン価格を逆算します。生成した正解YTMは `synthetic_yield_targets` に保存されるため、処理後に結果の誤差も確認できます。

現在の計算器で失敗しないよう、決済日は2026-08-20、利払日は毎月15日、30/360の端点に2月・31日を使わない規則的スケジュールです。実市場データではなく、性能確認・学習用の合成値です。PostgreSQLの同じバージョンとseedであれば値を再現できますが、生成ごとに別のrun IDで追加されます。

合成債券には、前回利払日も過去キャッシュフローとして記録します。バッチは決済日以前のキャッシュフローから前回利払日を特定し、価格計算には決済日より後のキャッシュフローだけを使います。

```bash
# DBだけを起動（初回は先に docker compose up --build を実行してもよい）
docker compose up -d db

# 例: 1,000件を生成。出力された Synthetic run ID を控える
docker compose exec -T db psql -U bond_app -d bond_yield \
  -v row_count=1000 -v seed=0.42 \
  < db/002_generate_synthetic_data.sql

# 指定runのpending件数を確認（12345は出力されたrun IDに置換）
docker compose exec db psql -U bond_app -d bond_yield -c \
  "SELECT status, count(*) FROM yield_requests WHERE bond_id LIKE 'SYNTH-12345-%' GROUP BY status;"

# Bash / Zsh の time でバッチ全体の経過時間を測定
time docker compose run --rm batch

# 処理件数と、既知YTMに対する最大誤差を確認
docker compose exec db psql -U bond_app -d bond_yield -c \
  "SELECT t.run_id, count(*) AS generated, count(x.request_id) AS calculated, max(abs(x.yield_rate - t.expected_yield)) AS max_abs_yield_error FROM synthetic_yield_targets t LEFT JOIN yield_results x USING (request_id) WHERE t.run_id = '12345' GROUP BY t.run_id;"
```

`time` は Bash / Zsh のシェル組み込み機能を使うため、GNU `/usr/bin/time` を別途インストールする必要はありません。表示形式はシェルによって異なります。計測値にはバッチコンテナの起動・DB接続も含まれ、純粋な計算時間ではありません。100件・1,000件・10,000件を別々に生成・処理して比べるのが簡単です。生成SQL自体にも `psql` の `\timing` を有効にしてあります。現在のバッチはrequestを順番に処理し、requestごとに債券条件・キャッシュフローの取得と結果保存を行うため、これはDBアクセスを含む全体の小規模な比較です。Auroraや本番負荷の性能を示すものではありません。

同じrunを再計測するには、`12345` をrun IDに置き換えてrequestをpendingに戻し、再実行します（既存結果はバッチのUPSERTで更新されます）:

```bash
docker compose exec db psql -U bond_app -d bond_yield -c \
  "UPDATE yield_requests SET status = 'pending', error_message = NULL, processed_at = NULL WHERE bond_id LIKE 'SYNTH-12345-%';"
time docker compose run --rm batch
```

生成データの削除（run ID単位）:

```sh
docker compose exec -T db psql -U bond_app -d bond_yield \
  -v run_id=12345 < db/003_cleanup_synthetic_data.sql
```

初回seedの書籍サンプルrequestはこのスクリプトでは更新・削除しません。DB volumeを作り直す操作は不要です。

## ToxiproxyでDB通信に遅延を加える

通常のCompose設定では、バッチはPostgreSQLへ直接接続します。遅延試験では追加の `docker-compose.toxiproxy.yml` を重ね、バッチとDBの間にToxiproxyを挟みます。通常設定は変更されないため、試験後は通常どおり `docker compose run --rm batch` を使えます。

```text
遅延試験: batch -> toxiproxy:8666 -> db:5432
制御API:   ホストの 127.0.0.1:8474 -> toxiproxy
```

まずDBとToxiproxyだけを起動し、制御APIが応答するまで待ちます:

```bash
docker compose -f docker-compose.yml -f docker-compose.toxiproxy.yml up -d db toxiproxy
until curl --fail --silent http://127.0.0.1:8474/version >/dev/null; do sleep 1; done
```

Toxiproxyが起動するたびに、DB向けプロキシを設定します。`/populate` は既存のプロキシ設定を置き換えるため、このコマンドは繰り返し実行できます。設定はToxiproxyコンテナ内に保持されます:

```bash
curl --fail --show-error --silent -X POST http://127.0.0.1:8474/populate \
  -H 'Content-Type: application/json' \
  -d '[{"name":"postgres","listen":"0.0.0.0:8666","upstream":"db:5432","enabled":true}]'
```

例として、上り・下りそれぞれに10msの遅延を加えます。これは通信1往復あたり約20msを追加する設定の目安です（TCPの実際の経過時間はパケットの流れなどにも左右されます）:

```bash
curl --fail --show-error --silent -X POST http://127.0.0.1:8474/proxies/postgres/toxics \
  -H 'Content-Type: application/json' \
  -d '{"name":"latency_upstream","type":"latency","stream":"upstream","attributes":{"latency":10,"jitter":0}}'
curl --fail --show-error --silent -X POST http://127.0.0.1:8474/proxies/postgres/toxics \
  -H 'Content-Type: application/json' \
  -d '{"name":"latency_downstream","type":"latency","stream":"downstream","attributes":{"latency":10,"jitter":0}}'
```

合成データの同じrunをpendingに戻してから、遅延試験用の設定で実行します:

```bash
time docker compose -f docker-compose.yml -f docker-compose.toxiproxy.yml run --rm batch
```

遅延を解除するには制御APIのresetを使います。プロキシ自体は残りますが、追加した遅延などのtoxicはすべて解除されます:

```bash
curl --fail --show-error --silent -X POST http://127.0.0.1:8474/reset
```

遅延なしの直接接続を比較する場合は、通常の `docker compose run --rm batch` を使い、同じ件数・同じ合成runで比べます。試験用Toxiproxyだけを止める場合は次のとおりです（PostgreSQLとそのデータは止めません）:

```bash
docker compose -f docker-compose.yml -f docker-compose.toxiproxy.yml stop toxiproxy
```

この試験はネットワーク遅延の影響を見るもので、Aurora固有の性能や可用性を再現するものではありません。Toxiproxyの設定はコンテナの再起動・再作成で失われるため、その場合は `/populate` から再設定します。制御APIのホスト公開先は `127.0.0.1` に限定しています。

## 計算例と制約

このサンプルは額面100あたりの価格・キャッシュフローを使います。年間クーポン率は小数（0.0037 = 0.37%）、頻度は年2回、クリーン価格は97.00、決済日は2022-08-23、直前利払日は2022-07-28です。サンプルの経過利息は約0.025694、ダーティー価格は約97.025694、年2回複利のYTMは約1.4187%になります。

現在の実装は、規則的なクーポン間隔と `30/360-BondBasis` の書籍例の範囲だけを扱います。2月・31日を含む日数計算の端点処理は誤った値を返さないよう明示的に未対応として拒否します。スタブ期間、営業日カレンダー、T+n 決済日の生成、休日調整、償還方法が異なる債券、他の日数計算法や複利方式、負のクーポンなどは対象外です。詳細は [計算メモ](docs/calculation-notes.md) を参照してください。

## 次に学べる拡張

1. 書籍の同じ入力で QuantLib-Python と照合し、日数計算・キャッシュフロー時点・利回りの差を説明できるようにする。
2. `30/360-BondBasis` の2月・月末規則と irregular schedule を、書籍または信頼できるライブラリの結果とテストしながら追加する。
3. DB schema change を初回 seed SQL から versioned migrations に置き換える。
4. バッチ実行 ID、処理件数・所要時間・再実行ポリシーを追加する。

## License

このリポジトリの学習用コードは [MIT License](LICENSE) で公開します。

## 安全メモ

`.env` の値はローカル Docker のみの便宜上の設定で、実シークレットとしては使わないでください。Docker Compose は PostgreSQL port を `127.0.0.1` のみに bind します。会社・顧客・本番データや勤務先情報をこの学習リポジトリへ入れない前提です。
