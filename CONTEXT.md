# Basket
A grocery app for one household over Lidl and Aldi in Dublin, which also keeps the loyalty cards of Tesco, Dunnes, Centra and Polonez: one shared shopping list, nightly price readings, loyalty cards. The glossary covers the shopping, product and price domain, not sign-in or deploy.

## Language

**List**:
The one shared shopping list; there are no per-user lists. Each line is a **List item**.

**List item**:
One line of the list (`ListItem`): free text, or a product picked from the **Shelf**, remembering the shop it was picked from.

**Shelf**:
The household's set of known **Products**, shown as tiles in **Browse**, a sheet opened from the List's add bar, where products are picked and added to the list without typing. There is no Shelf tab.

**Product**:
One thing the household buys, named in their own words. Shops' own pages hang off it as **Store listings**.

**Store**:
One of the shops a region offers (`Store`: Lidl, Aldi, Tesco, Dunnes, Centra, Polonez). Each has a set of **Shop roles**; the lists, the Plan and matching use only the shops with the reader role (Lidl and Aldi). The UI says "shop". Centra's old catalogue rows keep the `Centra` name and are read by nothing.
_Avoid_: shop, chain (see flagged ambiguities)

**Store listing**:
The page of one shop that sells a **Product** (`StoreListing`): where the nightly job reads its price. A person-confirmed listing is never replaced by matching.
_Avoid_: listing page, shop page

**Store product**:
One product in one shop's combined **Catalog** (`StoreProduct`), whether or not anyone buys it, keyed by the shop's own id.

**Catalog**:
The combined store catalog: every product of every shop, filled by **Sweeps**. Search and equivalents read it.

**Sweep**:
A nightly job that lists a shop's whole catalog (the Lidl catalog sweep, the Aldi sweep inside the price pull).

**Price observation**:
One dated price reading for a listing, one per listing per Dublin day (`PriceObservation`), with optional was-price, loyalty price and promo text.

**Price pull**:
The nightly Hangfire job (`PricePullJob`) that reads prices for the products the household buys.

**Promotion**:
A current offer shown in the Promotions view, ranked by unit price, with a "Lowest in 90 days" tag at its 90-day low.

**Match candidate**:
A shop page the matcher proposes as a product's equivalent (`MatchCandidate`), proposed, rejected, or settled (set aside while a crew link holds the shop), until a person confirms it on the match sheet.

**Equivalent**:
The product in another shop that stands for the same thing; confirmed by a person, or linked by basket and open to Unlink, never guessed by a model inside the app.

**Crew link**:
A page basket's crew linked as a product's **Equivalent** (`map-products apply`), marked Linked by basket on the shop row and open to Unlink. It counts as confirmed, a person's own choice replaces it, and an Unlink is remembered as a rejection.

**Alias**:
Another name for a product in the household's own words (`ProductAlias`); a typed list line that matches an alias links to the product.

**Language pack**:
A plug-in folder of public grocery words, unit and count words, inflection endings and receipt noise phrases for one language (`Language/Packs`); a household turns packs on in Settings, and the core names none of them.

**Trip**:
A shopping trip. The one with no close time is the open trip, not yet in History; ticking an item records it there with its shop and time, and "Done shopping" closes it into **History**.

**Unavailable item**:
A **List item** marked unavailable while shopping: not on the shelf at that shop, out of stock or not found (`UnavailableItem`). The line stays on the list, set aside from what is to buy, and the open **Trip** records it with the shop and who marked it; "Done shopping" files it into **History** and the line is to buy again.
_Avoid_: out of stock (one cause of it), deleted

**History**:
The closed trips, including those filed from Lidl Plus receipts and from a **Receipt photo**. A past trip can be reloaded onto the list.

**Receipt photo**:
A photo of a paper till receipt from a shop with the receipts role. A reader turns it into lines (name, quantity, price) and a total; the person checks every line, and only then is a **Trip** filed, with each matched line's price kept as the last price paid. The photo is not kept.
_Avoid_: scan, import

**Plan**:
The best shop for each list line, and whether one shop covers the whole list; if none does, the cheapest two-shop split. Unmatched or stale lines are flagged, never guessed.

**Walk order**:
The order a shop's sections are visited in, learned from the order items are checked off across closed trips, falling back to a seeded typical order.

**Scorecard**:
The report of which shop wins most of what the household buys and how much was saved, opened on demand.

**Most bought / Usually bought**:
Habits counted from closed trips: most bought is the number of trips that bought a product; usually bought is at least 2 of the latest 10 closed trips.

**Shop roles**:
What a shop does for the household, set by the region plugin: **reader** (a catalogue source exists that basket may read nightly), **card** (it has a loyalty card the household can keep) and **receipts** (its prices can come from the household's own receipts). The main and second shop are the first two readers. **My shops** is the household setting that chooses which of the region's shops the household uses; Cards, History and the shop pickers show only those.

**Loyalty card**:
A shop's loyalty card kept once for the household (`LoyaltyCard`), its number encrypted at rest, shown as a barcode at the till.

**Lidl Plus**:
Lidl's loyalty service, connected by pasting a token once; its receipts become closed trips and its coupons can price the Lidl line.

**PC reader** (removed):
The Node program on the owner's PC that read Tesco and Dunnes pages. Removed on the Lidl-first vision; its **Ingest token** table (`IngestToken`) stays with its old rows.

**Fleet**:
The org's machine identity (`fleet-agent`), whose scope `basket:catalog-add` lets automation add products to the catalog and link their pages.

## Relationships
- A **Product** has one **Store listing** per **Store** at most, and many **Aliases** and **Match candidates**.
- A **Store listing** has many **Price observations**, one per Dublin day.
- A **List item** is either free text or linked to a **Product**; ticking it records it in the open **Trip**.
- "Done shopping" closes the open **Trip** into **History**.
- The **Plan** is computed from the **List**, the latest **Price observations** and the confirmed **Equivalents**.
- A **Loyalty card** belongs to one **Store** with the card role, one per shop.
- The **Fleet** uses scoped machine endpoints (catalog add only, since the PC reader was removed).
- **Most bought** and **Usually bought** are counted from **History**; nothing is stored for them.
- Marking a **List item** unavailable records an **Unavailable item** in the open **Trip**; ticking the line or putting it back takes the record out, and deleting the line keeps it.

## Flagged ambiguities
- **Store** (code: `Store` enum, `Prices/Store.cs:6`, `Data/ListItem.cs:35`) and **shop** (UI and docs, e.g. `Data/ListItem.cs:7`, `docs/decisions.md:308`) are the same concept.
- **Store listing** (`StoreListing`, per-shop page of a product) and **Store product** (`StoreProduct`, catalog row of a shop) are different things and easily confused; `Data/Product.cs:61` links a listing to a catalog row.
- **Shelf** (UI) is the set of `Product` rows; it appears in doc comments, endpoints and the UI, not as a domain class (only private test helpers).
- **Trip** / **History**: the open trip is a Trip but is excluded from History (`Data/Trip.cs:35`).

