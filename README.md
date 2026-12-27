# basket

Grocery app over Lidl, Aldi, Tesco and Dunnes in Dublin: one shared shopping list, nightly prices and loyalty cards.

Its scope and measures are in [VISION.md](VISION.md): the list, Lidl Plus receipts and an Aldi price beside Lidl's.

Built for one household first. On the phone it keeps one shared shopping list: ticking an item records it in the open trip at the shop it was bought at, and "Done shopping" closes the trip into History. The Plan tab shows the best shop for each line, the Shelf tab keeps the products the household buys, and the shops' prices are read every night. The four shops' loyalty cards are kept as barcodes for the till. It does not order or pay for groceries, and it is not a service for other households. Matching is covered in [docs/decisions.md](docs/decisions.md).

## Install

Needs the .NET 10 SDK, Node 22 and Docker. The `@lifekit-hq/*` packages install from GitHub Packages, so export a token with `read:packages` as `NODE_AUTH_TOKEN` first.

```sh
docker compose -f docker/docker-compose.dev.yml up -d   # Postgres on 127.0.0.1:55432
( cd frontend && npm ci )
( cd pc-reader && npm ci )
```

## Usage

```sh
dotnet run --project backend/src/Basket.Api             # API on http://localhost:3310
( cd frontend && npm start )                            # Angular on http://localhost:4200, proxies /api
```

On first start the API turns the development `Auth:BootstrapToken` (in `appsettings.Development.json`) into an owner invite; open `http://localhost:4200/join#<that token>` to register. Passkeys work on `localhost`.

The code is in `backend/` (.NET 10 minimal API), `frontend/` (Angular on [lifekit-common](https://github.com/lifekit-hq/lifekit-common)), `pc-reader/` (the Node program that reads the shops the server cannot reach) and `docker/` (one image, the production compose project). The rules behind each behaviour are in [docs/decisions.md](docs/decisions.md), and the VPS runbook (secrets, first start, the tailnet address) in [docs/vps-setup.md](docs/vps-setup.md).

## Status

Tiers: production is in weekly use; experimental is built but not yet answering; frozen works and gets bug fixes only; out of scope is being removed.

| Capability | Tier |
| --- | --- |
| Shared shopping list, trips and History | production |
| The Plan's best shop per line and the By shop page | experimental |
| Nightly Lidl and Aldi prices and 90-day price history | production |
| The Promotions view | frozen |
| Loyalty cards as barcodes, numbers encrypted at rest | frozen |
| Sign-in through the org identity provider | production |
| Passkey sign-in and one-time invite links (being retired) | out of scope |
| Your preferences (theme mode and seed colour) per account | production |
| Lidl Plus receipts and coupons, once Lidl Plus is connected | experimental |
| Tesco and Dunnes prices read from the owner's PC by `pc-reader` (being removed) | out of scope |
| Shelf matching across shops, with suggestions confirmed by hand | experimental |
| Scorecard of shop savings and the typical walk order of each shop | frozen |

## Contributing

Ask questions in [the issues](https://github.com/dsdevq/basket/issues). Pull requests are accepted; see the [contributing guide](https://github.com/dsdevq/.github/blob/main/CONTRIBUTING.md) and the [code of conduct](https://github.com/dsdevq/.github/blob/main/CODE_OF_CONDUCT.md). Pull request titles are Conventional Commits. Run `.devclaw/verify` before opening one: it runs what CI runs, in CI's order, and [AGENTS.md](AGENTS.md) lists the smaller commands.

## License

[MIT](LICENSE) © dsdevq
