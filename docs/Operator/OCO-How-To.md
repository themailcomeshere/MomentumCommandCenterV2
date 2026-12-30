# OCO buy with a percent limit and stop (thinkorswim desktop)

Flowchart: [Trade-Flow-OCO.svg](Trade-Flow-OCO.svg). Practice in paperMoney first. The READY and SELL signals did not pass testing (`docs/Research/Signal-Exit-Test-20261230.md`). This is how the order works, not advice on which percentages to use.

## The words
- **OCO** (one cancels other): two sell orders; when one fills, the other is cancelled.
- **1st trgs OCO**: the buy is sent first; its two sells start only after it fills.
- **Stop** (`STP`): below the buy price. When hit, sells at market. The exit is near certain, the price is not.
- **Stop limit** (`STPLMT`): when hit, becomes a limit order. In a fast drop it may not fill and you stay in. For protection, use the plain stop.

## The percentages
- Limit sell price = buy price x (1 + gain %).
- Stop price = buy price x (1 - loss %).
- Shares = most dollars you accept losing / (buy price x loss %). A stop can fill worse than its price, so the loss can be larger.

Example only, not tested: buy 20.00, gain 5%, loss 2%: limit 21.00, stop 19.60. With 40.00 as the most to lose, 100 shares.

## Set it up (Active Trader, from the thinkorswim manual)
1. Open **Active Trader** for the symbol. Set the share quantity.
2. In the order template menu choose **TRG w/bracket**. A **Limit** order and a **Stop** order appear. Keep both ticked.
3. For the offsets, click the small grey box right of **Link** and choose **percent**. Limit offset positive, stop offset negative.
4. Set time in force to **DAY** on all three.
5. Keep **Auto Send** off, so a confirmation window appears before anything is sent.
6. Click the **Bid Size** column at your buy price (at or below the market makes a buy limit).
7. The confirmation window is your waiting point: read the three prices, and send only on `EXECUTION READY`.

Another way: right-click in the Bid Size column, **Buy custom** > **with OCO Bracket**, edit the order, then send.

While a ticket waits, the price moves. If the buy price no longer fits, delete it and click again.

## Changing the limit sell on SELL
1. **Monitor** tab, **Working Orders**: right-click the limit sell, **Cancel/Replace order**.
2. Set the price to the bid, confirm, send.
3. Check the link icon still joins it to the stop. The manual does not say whether the link survives a change: test this in paperMoney before using real money.

Do not send a separate, extra sell order while the two exits are working.

## Not verified
- Exact look of the percent control in your version.
- Whether Cancel/Replace keeps the OCO link.
- Stops are reported to trigger only in regular hours (06:30-13:00 AZ daylight time, 07:30-14:00 standard time); from a third-party source, not confirmed.

Sources: [thinkorswim manual: Active Trader, Entering Orders](https://toslc.thinkorswim.com/center/howToTos/thinkManual/Trade/Active-Trader/AT-Entering-Orders); [JorgAI guide](https://jorgai.com/blog/schwab-thinkorswim-stop-loss-trailing-stop-oco) (third party).
