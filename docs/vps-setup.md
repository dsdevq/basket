# VPS setup (runbook)

How basket runs on the lifekit VPS and what is left to do for the first start. Nothing here is done by the code
change itself: the secrets file is created and encrypted on the box side, the first deploy runs there.

## Shape

| Piece | Where |
|---|---|
| Compose project | `basket` (`docker compose -p basket ...`), file `docker/docker-compose.prod.yml` |
| App | container `basket-app`, **256 MB**, listens on `127.0.0.1:3310` only |
| Database | container `basket-db` (Postgres 17), **192 MB**, no published port, volume `basket_pgdata` |
| Data Protection keys | volume `basket_keys`, mounted at `/keys` (keeps the sign-in cookie valid across deploys) |
| Image | `ghcr.io/dsdevq/basket:<full commit SHA>`, built once per `main` commit by CI (`ci.yml`, job `image builds`, arm64) and pulled by the deploy; nothing is built on the box |
| Secrets | `docker/.env.sops` in the repo, encrypted with SOPS + age; `docker/deploy.sh` decrypts it into the git-ignored `docker/.env` |
| Address | `https://lifekit-vps.tail1cb676.ts.net:3310` (tailnet only; the public Funnel on :10000 was retired in the 2026-11-15 tailnet cutover) |

Port 3310 was free on the box when this was written (checked with `ss -ltn`); re-check before the first start.
Historical: until the 2026-11-15 tailnet cutover basket was public through a Tailscale Funnel on port 10000 (443 belongs to xui).
That address is retired and unreachable; use the tailnet address above.

## First start

### 1. Create the encrypted secrets file

`docker/.env.sops` holds the values `docker/.env.example` documents. It is encrypted to the age recipients in `.sops.yaml`
(the captain's key and basket's own deploy key), so either decrypts it and it is safe in git. It needs `sops` and `age`
installed; never use the captain's private key on the box, the deploy uses basket's own key
(`~/.config/sops/age/basket.agekey`, or `SOPS_AGE_KEY_FILE`).

It is committed and `docker/deploy.sh` requires it: a missing file fails the deploy, there is no other source for the
secrets. To create it from scratch (a fresh install), write the plaintext first (`umask 077`), then encrypt it:

```sh
sops encrypt --input-type dotenv --output-type dotenv --filename-override docker/.env.sops \
  plaintext.env > docker/.env.sops
```

The plaintext holds `PUBLIC_ORIGIN` and `POSTGRES_PASSWORD=$(openssl rand -hex 24)`; delete the plaintext after encrypting.
An older `docker/.env.sops` may still hold a `BOOTSTRAP_TOKEN` line. Nothing reads it since the org-only sign-in (`docs/decisions.md` "Org sign-in only"), so drop the line the next time the file is edited.

Change a value with `docker/secrets-edit.sh` (decrypts into `$EDITOR`, re-encrypts on save, leaves no plaintext).

To accept the fleet's machine identity, also add `FLEET_AGENT_AUTHORITY` and `FLEET_AGENT_BACKCHANNEL_AUTHORITY` (not
secrets; `docker/.env.example` and `docs/decisions.md` "Fleet identity" say what each is). Both empty keeps the path off.

Optional error reporting (docs/decisions.md "Error reporting to the shared tracker"): add `BASKET_ERRORS_DSN` and
`BASKET_BROWSER_ERRORS_DSN` to `docker/.env.sops` with `docker/secrets-edit.sh`, from the tracker project `basket` that
lifekit-stack's `scripts/errors/add-project.sh basket` creates. Both empty reports nothing. After a deploy,
`docker exec basket-app dotnet Basket.Api.dll report-test` sends one test exception and exits 0 once the tracker took it.

The app joins the external Docker networks `identity-oidc` and `lifekit-shared` (the box Prometheus scrapes
`/metrics` over the latter). lifekit-stack's deploy creates both; `deploy.sh` does not, and `up` fails if either is missing.

Sign-in is only through the org Logto account. The four required `AUTH_OIDC_*` values in `docker/.env.example` (the client secret is a
secret) must be set, or nobody can sign in (`docs/decisions.md` "Org sign-in only").

### 2. Start the stack

```sh
echo "$GHCR_TOKEN" | docker login ghcr.io -u <user> --password-stdin   # read:packages; the workflow does this itself
IMAGE_TAG=<full commit SHA> docker/deploy.sh   # platform contract (static), pulls the image, starts basket-app + basket-db, waits for "healthy", platform contract (live)
```

The normal route is the **Deploy to VPS** workflow (`.github/workflows/deploy.yml`) on a self-hosted runner: it starts
when CI succeeds on `main`, after the `image builds` job published that commit's image, and deploys that SHA. To roll
back, run it by hand (`workflow_dispatch`) with an older full SHA in `sha`, or run the script with that `IMAGE_TAG`.

Check: `curl -s http://127.0.0.1:3310/api/health/ready` returns `Healthy`, and
`docker stats --no-stream basket-app basket-db` stays under 256 MB / 192 MB.

### 3. Funnel (retired)

The public Funnel on port 10000 was switched off in the 2026-11-15 tailnet cutover; there is nothing to turn on here. basket answers on the tailnet address `https://lifekit-vps.tail1cb676.ts.net:3310`.

### 4. Owner account and household members

A fresh install starts with no account. The app creates none on start (its first-run step only migrates the database and
seeds the roles), so the first person to sign in creates a Member, and the owner role is granted once in the database.

1. Give the person the `basket` app role in the org Logto. Their first sign-in through the org account then creates their
   account as a Member, as long as every usable account already holds an org login (`docs/decisions.md` "Org sign-in").
2. For the owner, once the owner has signed in (which created their Member role), switch that role to Owner. Switching
   rather than adding keeps one role per person, so People lists them once:

```sql
UPDATE user_roles SET role_id = (SELECT id FROM roles WHERE normalized_name = 'OWNER')
WHERE role_id = (SELECT id FROM roles WHERE normalized_name = 'MEMBER')
  AND user_id = (SELECT id FROM users WHERE normalized_email = upper('owner@example.org'));
```

Run it with `docker exec -i basket-db psql -U basket basket`. Every later household member needs only step 1.

## Self-hosted runner

The deploy workflow runs on `runs-on: [self-hosted, lifekit-vps, basket]`. The runner is registered and online as
`lifekit-vps-basket`, with the labels `lifekit-vps` and `basket`. It runs on the VPS as the standard system service
`actions.runner.dsdevq-basket.lifekit-vps-basket.service`, installed with the runner's own `svc.sh` and enabled under
`multi-user.target`, so it is set to start at boot. It shares the restart drop-in with the other runners on the box, which
lifekit-stack's `install-runner-restart.sh` installs. CI itself runs on GitHub-hosted runners and does not use it.

Check it:

- `systemctl status actions.runner.dsdevq-basket.lifekit-vps-basket.service` shows `active (running)`.
- `systemctl is-enabled actions.runner.dsdevq-basket.lifekit-vps-basket.service` prints `enabled`.
- In the repository's Settings > Actions > Runners, `lifekit-vps-basket` is listed as Idle or Active.

Undo it: in the runner's folder (the one holding `svc.sh`), as root, run `./svc.sh stop` and then `./svc.sh uninstall`.
Deploys then queue until a listener runs again: `./svc.sh install <deploy user>` and `./svc.sh start`, from the same folder.
These commands do not remove the drop-in, which is shared with the other runners.

The runner needs `docker`, `docker compose`, `curl`, `python3`, `sops` and basket's age key, plus the contract checker at `/srv/lifekit-stack/scripts/platform-contract.py`.
`sops` and `age` may sit in the deploy user's `~/.local/bin`: a hand-started runner listener has a bare `PATH`, so
`docker/deploy.sh` appends that directory itself (a system `sops` still wins).
The workflow logs in to ghcr with `GITHUB_TOKEN`, so the `ghcr.io/dsdevq/basket`
package must let this repo's Actions read it (package settings > "Manage Actions access"; CI creates the package on its
first push). The image build in CI also reads the `@lifekit-hq` packages with `GITHUB_TOKEN`.

## Operating it

| Task | Command |
|---|---|
| Logs | `docker compose -p basket -f docker/docker-compose.prod.yml logs -f app` |
| Redeploy a commit | `IMAGE_TAG=<full SHA> docker/deploy.sh` (also runs the platform contract; `docs/decisions.md` "The platform contract") |
| Check the platform contract | `python3 /srv/lifekit-stack/scripts/platform-contract.py --project basket` |
| Restart | `docker compose -p basket restart app` |
| What the fleet sees of basket's queues (the match review queue, failed nightly jobs; read-only) | `docker exec basket-app dotnet Basket.Api.dll fleet-queue` (`docs/decisions.md` "The fleet reads basket's queues") |
| Find the receipt-link passes (run ids, products made, lines linked, undone or not) | `docker exec basket-db psql -U basket basket -c "select id, ran_at, products_created, lines_linked, undone_at from receipt_link_run order by ran_at"` |
| The crew's mapping of Shelf products (export read only; apply a decisions file; undo one run; back up first) | `docker exec basket-app dotnet Basket.Api.dll map-products export`; `docker exec -i basket-app dotnet Basket.Api.dll map-products apply - < decisions.json` (the container is read only, so the file goes in on standard input); `... map-products undo <run id>` (`docs/decisions.md` "The crew links matches") |
| Undo one receipt-link pass (resets its lines to plain text and deletes the products it made; back up first) | `docker exec basket-app dotnet Basket.Api.dll undo-receipt-links <run id>` (`docs/decisions.md` "Lidl Plus receipts") |
| Back up the database | `docker exec basket-db pg_dump -U basket basket > basket-$(date +%F).sql` |
| Stop (keeps data) | `docker compose -p basket -f docker/docker-compose.prod.yml down` |

Migrations run on app start (`FirstRunSetup`), so a deploy migrates the database. Never `down -v`: it deletes the
database volume.

## Things to know

- **Tailnet surface.** The sign-in page is reachable only from devices on the tailnet. The defences: sign-in only through
  the org account, rate limits on the sign-in routes, an `Origin` allow-list on writes, strict cookie and security headers
  (see `docs/decisions.md`).
- **Cookie scope.** Browsers share cookies between ports of one host. Other services on
  `lifekit-vps.tail1cb676.ts.net` receive basket's cookie; the `__Host-` prefix and the unique name keep them from
  setting or overwriting it. A custom domain later removes the caveat.
- **Memory.** The app container is capped at 256 MB and Postgres at 192 MB; the box has little headroom, so do not
  raise them without checking `free -m` first.
