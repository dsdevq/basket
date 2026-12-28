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

The plaintext holds `PUBLIC_ORIGIN`, `POSTGRES_PASSWORD=$(openssl rand -hex 24)`
and `BOOTSTRAP_TOKEN=$(openssl rand -base64 33 | tr '+/' '-_' | tr -d '=')`; delete the plaintext after encrypting. `BOOTSTRAP_TOKEN` is the owner's one-time sign-up secret (at least 32 characters). Keep it out of chat logs
and tickets: whoever has it while no user exists can register as owner.

Change a value with `docker/secrets-edit.sh` (decrypts into `$EDITOR`, re-encrypts on save, leaves no plaintext).

To accept the fleet's machine identity, also add `FLEET_AGENT_AUTHORITY` and `FLEET_AGENT_BACKCHANNEL_AUTHORITY` (not
secrets; `docker/.env.example` and `docs/decisions.md` "Fleet identity" say what each is). Both empty keeps the path off.

The app joins the external Docker networks `identity-oidc` and `lifekit-shared` (the box Prometheus scrapes
`/metrics` over the latter). lifekit-stack's deploy creates both; `deploy.sh` does not, and `up` fails if either is missing.

Sign-in through the org Logto is a separate optional path: the five `AUTH_OIDC_*` values in `docker/.env.example` (the
client secret is a secret) switch it on, and all empty keeps sign-in passkey-only. Account linking is in the callback now (an
existing passkey account links on its first provider sign-in, and nobody is created beside an unlinked account), but leave them
empty in production until the sign-in pages it redirects to (`/access-denied`, `/link-required`) ship (`docs/decisions.md` "Org sign-in").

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

### 4. Register the owner

Open `https://lifekit-vps.tail1cb676.ts.net:3310/join#<BOOTSTRAP_TOKEN>` on the owner's phone, enter a name, and
create the passkey. The link works once and for 24 hours after the app started; if it lapsed, restart the app
(`docker compose -p basket restart app`) to open a fresh 24 hours - it only does so while no user exists.

Then, in the app: **More > People > Invite someone** makes her a one-time link (24 hours). Send it over a private
channel. After the owner exists, `BOOTSTRAP_TOKEN` does nothing; remove it from the env file or rotate it.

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
| Back up the database | `docker exec basket-db pg_dump -U basket basket > basket-$(date +%F).sql` |
| Stop (keeps data) | `docker compose -p basket -f docker/docker-compose.prod.yml down` |

Migrations run on app start (`OwnerBootstrap`), so a deploy migrates the database. Never `down -v`: it deletes the
database volume.

## Things to know

- **Tailnet surface.** The sign-in page is reachable only from devices on the tailnet. The defences: passkey-only accounts, invite
  links that work once for 24 hours, rate limits on sign-in and invite routes, identical answers for every kind of bad
  invite, an `Origin` allow-list on writes, strict cookie and security headers (see `docs/decisions.md`).
- **Cookie scope.** Browsers share cookies between ports of one host. Other services on
  `lifekit-vps.tail1cb676.ts.net` receive basket's cookie; the `__Host-` prefix and the unique name keep them from
  setting or overwriting it. A custom domain later removes the caveat.
- **No passkey recovery in M1.** A person with a second passkey removes the lost one under Settings > Security. If a
  phone is lost and it held the only passkey (not synced), the owner makes a new invite for that person. If the owner loses theirs with no synced passkey, the last resort is a reset that also clears the list:
  `docker exec -it basket-db psql -U basket basket -c 'TRUNCATE users, list_item, invite CASCADE;'`, then restart the app
  (a fresh owner invite opens from `BOOTSTRAP_TOKEN`) and register again. Take a `pg_dump` first.
- **A join link that does nothing.** Every request log line carries `ua=`, `ch-ua=` and `lang=` (the browser's
  User-Agent, client hint and language). Static files in the log but no `/api/session` from that `ua=` means the app
  never started in that browser; the page then shows "Something went wrong" with an error name and a Reload button
  (after 15 s if the script never ran), or "Cannot reach basket" with Try again when the API could not be reached.
  The invite token is in the URL fragment and is never logged.
- **A passkey that will not create on the join page.** When the browser refuses, the page posts a fixed-label report
  to `POST /api/auth/passkey-failure` and the app logs one `Join passkey failed:` warning (the `ua=` request line sits
  beside it). Its `kind=` says what happened: `no-api`, `insecure-context`, `not-supported`, `security` and `blocked`
  (the browser refused at once, typical of an in-app browser such as Telegram's) all show "Open this link in your
  browser" with a Copy link button; `cancelled` is a dismissal or a slower refusal and shows the try-again notice with
  the same open-in-Safari-or-Chrome hint and Copy link button. `elapsedBucket=` (`instant` or `later`) and
  `credentialNull=` tell a real dismissal from a slow in-app refusal. The usual fix is to send the link again and ask
  her to open it in Safari or Chrome.
- **Memory.** The app container is capped at 256 MB and Postgres at 192 MB; the box has little headroom, so do not
  raise them without checking `free -m` first.
