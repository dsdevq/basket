# basket — AGENTS.md

## What this is

A grocery app over Lidl and Aldi in Dublin, with Lidl first: one shared shopping list, nightly prices and loyalty cards, for one household. Its scope is in [VISION.md](VISION.md); [CONTEXT.md](CONTEXT.md) holds the domain words. The repository is public, so no secret, token or plaintext env file is ever committed; deploy secrets are SOPS + age in `docker/.env.sops`, and `.env*` is git-ignored.

## Commands

`@lifekit-hq/*` packages install from GitHub Packages: export `NODE_AUTH_TOKEN` (a token with `read:packages`) before any `npm ci`.

```bash
# Setup:
docker compose -f docker/docker-compose.dev.yml up -d      # dev Postgres on 127.0.0.1:55432
( cd frontend && npm ci )

# Check (the one command that runs what CI runs, in CI's order; Docker or a local Postgres 17 needed):
.devclaw/verify

# Run:
dotnet run --project backend/src/Basket.Api                  # API on http://localhost:3310
( cd frontend && npm start )                                 # Angular on http://localhost:4200, proxies /api

# Test one part:
scripts/test-backend.sh                                      # backend against a throwaway Postgres container
BASKET_TEST_POSTGRES="Host=localhost;Port=55432;Username=basket;Password=basket-dev;Database=postgres" \
  dotnet test backend/Basket.sln                             # against the dev database
( cd frontend && npm run e2e )                               # Playwright, on the prod build

# Deploy: none by hand. Every push to main that passes CI deploys the image CI published (.github/workflows/deploy.yml).
```

## Generic core

basket is public and meant for other people too. Design features and architecture generically, so they fit any user, language and region. A household's own needs, such as list words in one language, plug in as configuration, never as built-in special cases: no language, country, currency, time zone or shop is written into the core.

## Where truth lives

- Domain words and their meanings: [CONTEXT.md](CONTEXT.md).
- Each rule behind a behaviour (matching, plan, promotions, auth, sweeps), and why: [docs/decisions.md](docs/decisions.md). Read it before changing one.
- Deploy, secrets, first start and the tailnet address: [docs/vps-setup.md](docs/vps-setup.md).
- What is built and how to run it: [README.md](README.md).
- CI: `.github/workflows/ci.yml`. The gold standard's checks: `.github/workflows/standard.yml` on every pull request, `.github/workflows/health.yml` (community profile and Scorecard) on main and weekly, `.github/workflows/codeql.yml` for code scanning.
- Code: `backend/src/Basket.Api/` (.NET 10 minimal API; modules Auth, Lists, Cards, Regions (the one plugin for time zone, currency, culture and shops; Ireland is the default), Prices with Sweeps and Promotions, Matching, Language (the generic reader of typed words, with its packs in `Language/Packs`), Settings, Plan, Scorecard, LidlPlus, Preferences, Walk, Data for EF Core and Postgres, Infrastructure); `backend/tests/Basket.Tests` (xUnit, recorded shop pages in `Fixtures`); `frontend/` (Angular on lifekit-common, phone-first with bottom sheets); `docker/` (one image, the API serves the Angular build).
- Design: the library's. A finding in a lifekit-common component, token or page template is fixed there, never excepted here.

## Held paths

Their merge waits for the owner's click, whatever the checks say:

- `docker/.env.sops`, `.sops.yaml`, `docker/deploy.sh`: secrets and the deploy that decrypts them.
- `backend/src/Basket.Api/Auth/`: sign-in through the org account (OIDC), and the fleet's machine identity.
- `backend/src/Basket.Api/Data/Migrations/`: a destructive migration (the migrations themselves are additive, see Gotchas).
- `frontend/e2e/screens.spec.ts-snapshots/*-linux.png`: the look of a screen; CODEOWNERS asks the owner's review.

## Smoke journeys

None yet. The shared smoke job is waived in `.github/workflows/standard.yml` until a read-only account for the deployed stack is decided, since sign-in is the org sign-in, with no password to script.

## Gotchas

- A new `Directory.Build.props` element must not contain `--` in an XML comment: the props file then fails to load silently and the target framework goes empty. Write comments without double hyphens.
- Each project's `packages.lock.json` is committed. After a package change, run `dotnet restore` (in the SDK image, as the Dockerfile does) and commit the lock files; CI and the image restore with `--locked-mode`, so a stale lock fails the build.
- A screen with no baseline image fails CI. Never generate the Linux baselines locally: a local mismatch of a few anti-aliased pixels is settled by CI. Rewrite them only with the **Update screen baselines** workflow (manual dispatch) on the branch that changed the screen, then review the images in its commit.
- EF Core migrations in `backend/src/Basket.Api/Data/Migrations` are additive and run on app start, so a deploy migrates. Name them `<yyyyMMddHHmmss>_<Name>`, ordered after the latest on main. Never `docker compose down -v`: it deletes the database.
- A script that starts a container sources `scripts/container-reaper.sh`. A container started by hand (a live API to try against) gets `--rm --label basket.run=manual` and is removed with `docker rm -f` when done.
- Tests never hit a shop: parsers are tested on the recorded pages in `backend/tests/Basket.Tests/Fixtures`.
- Conventional commits (`feat(list): …`, `fix(plan): …`). `CHANGELOG.md` is written by release-please; never edit it by hand.
- `.devclaw/verify` skips the screen baseline comparisons off x86_64 Linux, because the CI images settle them; CI is the gate for those.
