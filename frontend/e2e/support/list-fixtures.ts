// The shopping list and its trip history as the screen specs' mock API serves them to a signed-in visitor.

export const ITEMS: {
  text: string;
  checked: boolean;
  productId?: string;
  store?: string;
  boughtStore?: string;
  unavailableStore?: string;
}[] = [
  {text: 'Milk', checked: false},
  {text: 'Bread', checked: false},
  {text: 'Apples', checked: false},
  {text: 'Rice', checked: true, boughtStore: 'lidl'},
  {text: 'Whole milk 2L', checked: false, productId: 'p1', store: 'aldi'},
  // Not on the shelf at Lidl this trip: the list sets it aside in its own section.
  {text: 'Oat milk', checked: false, unavailableStore: 'lidl'},
].map((item, i) => ({
  id: `item-${i}`,
  ...item,
  productId: item.productId ?? null,
  store: item.store ?? null,
  boughtStore: item.boughtStore ?? null,
  unavailable: item.unavailableStore !== undefined,
  unavailableStore: item.unavailableStore ?? null,
  quantity: null,
  note: null,
  imageUrl: null,
  addedAt: '2026-11-03T09:00:00Z',
  addedBy: {id: 'u1', name: 'Anna'},
  checkedAt: null,
  checkedBy: null,
}));
export const TRIPS = {
  trips: [
    {
      id: 'trip-2',
      closedAt: '2026-11-05T12:00:00Z',
      items: [
        {text: 'Whole milk 2L', by: 'Anna'},
        {text: 'Sourdough bread', by: 'Anna'},
        {text: 'Bananas', by: 'Ben'},
      ],
      unavailable: [{text: 'Oat milk', store: 'lidl'}],
    },
    {
      id: 'trip-1',
      closedAt: '2026-10-29T12:00:00Z',
      items: [{text: 'Rice', by: 'Ben'}],
      unavailable: [],
    },
  ].map(trip => ({
    ...trip,
    unavailable: trip.unavailable.map((item, i) => ({
      id: `${trip.id}-unavailable-${i}`,
      text: item.text,
      markedAt: trip.closedAt,
      markedBy: {id: 'u1', name: 'Anna'},
      store: item.store,
    })),
    items: trip.items.map((item, i) => ({
      id: `${trip.id}-item-${i}`,
      text: item.text,
      checkedAt: trip.closedAt,
      checkedBy: {id: item.by === 'Anna' ? 'u1' : 'u2', name: item.by},
      productId: item.text === 'Whole milk 2L' ? 'p1' : null,
    })),
  })),
  hasMore: false,
};
