# basket vision

## Purpose

basket is the shared shopping list one household uses for its weekly Lidl shop in Dublin. It keeps the list, records each trip when items are ticked, files every Lidl Plus receipt into History, and shows Aldi's price beside Lidl's so the household can see when the other shop is cheaper. It does not order or pay for groceries.

## Who it serves

- The household's two members, signed in through the org sign-in on their phones: a list both can add to and tick, and a History of what each trip cost.
- The owner, who runs it: a nightly read that needs no attention and a short list of what is frozen or being removed.

It serves one household today and is built so any household can run its own copy, in its own language and region.

## Accepts

- A change to the shared list, its trips or History that a person notices while shopping at Lidl.
- A change that files a Lidl Plus receipt into History, or reads one more of its fields.
- A change that reads Aldi's prices for products on the Shelf and shows them beside Lidl's, or confirms a match between the two shops.
- A change that keeps a loyalty card for another shop of the region (Tesco, Dunnes, Centra, Polonez), as a card the household shows at the till; such a shop has no price reader.
- A change that keeps the nightly reads, the deploy or the dependencies working, with no new behaviour.
- Bug fixes in the frozen pieces below. They stay as built: a feature change to one needs a new decision first.
  - Promotions, the Scorecard, loyalty cards as barcodes and the walk order.

## Resists

- A reader for Tesco, Dunnes or Centra, or any shop that refuses automated reads. A shop joins only when its price can be read nightly without a person's PC.
- Centra offers, the `pc-reader` program and the four-shop Plan: they are removed, not extended.
- Passkey sign-in and invite links. The org sign-in is the only sign-in, and the passkey code is removed.
- Ordering, payment, or a second list per person.
- A new shop's coupons before Lidl Plus coupons are kept.

## Success

- A list trip with at least one tick in at least 3 of every 4 weeks.
- Every Lidl Plus receipt is in History by the next morning.
- A second shop's price (Aldi) for at least 20 of the 30 most-bought products by the end of M2.

## Milestones

- **M1 Vision and cleanup**: done when this file, the README status and the removals above (the PC reader, Centra, passkey sign-in) have merged, and the dependency pull requests are settled.
- **M2 A comparison that answers**: done when the Aldi price measure above holds and the Plan shows Lidl against Aldi for those products.
