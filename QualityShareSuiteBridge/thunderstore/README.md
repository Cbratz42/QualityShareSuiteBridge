# Quality ShareSuite Bridge

Compatibility bridge between **ItemQualities** and **ShareSuite**.

- Quality items are shared only if their base item would be shared (respects the ShareSuite blacklist).
- Quality printers no longer eat the item and give nothing or the wrong item.
- When a quality item is blocked from sharing, a note is appended to ShareSuite's pickup chat message (`Chat > AnnounceBlockedItems` in the config).

Requires ItemQualities and ShareSuite.
