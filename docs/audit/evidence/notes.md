# AUDIT NOTES (phase1) - plan: P1 finance report -> P2 perf -> P3 customer app -> P4 Flutter admin+cashier (mobile/ ALREADY has cashier+manager: extend) -> P5 test -> P6 cross-app verification. 7 separate reports. Read-only until P4. never touch sprmrkt.
READ so far (besides summary): Partners all, Employees, Finance create*, AtCost, Stocktake approve/count, Transfers, Waste/Complimentary, Drafts, Ordering, Coupons, Loyalty
NEW findings:
- E1 EmployeeHandlers RecordAsync `deducted > OutstandingAdvance`: outstanding negative (goods returned after salary deduction) => 0 > -10 => salary AND advance rejected. CONFIRM by test
- F1 CapitalTransaction never touches drawer (no PaidFromDrawer) -> variance
- T1 in-transit transfer inventory not in capital value; no partial receive/loss/cancel; no inter-branch settlement though partners per-branch
- S1 stocktake: offline sale before count but arriving after => double decrease + false shortage loss
- W1 waste/complimentary daily threshold sums across branches (no BranchId filter)
- A1 at-cost replay re-quotes first => replay may return error
- D1 draft PaidNowAmount not rounded; no compare of ExtractedInvoiceTotal vs computed
- O1 order FEFO picks expired batch; single batch must cover line
READ: Catalog pricing/promos, all Reporting except those below, GetSaleInvoices, closings list, stock
- R1 GetReturnFrequencyByProduct sums item.Quantity across different units (carton+piece) - defect low
- R2 GetStagnantProducts one row per batch stock (duplicates), R3 Reorder inner-joins Stocks => product with min stock but no Stock row never flagged
- PublicCatalog doesn't expose MaxQuantityPerInvoice -> customer estimate may differ from server
READ: WPF CartLine/Promo/Refund/Closing/Sale/Return/Void, Flutter cashier all (mirrors server math OK), Customer app money bits
- C1 CONFIRMED opening float: closing comment (CompleteCashClosing ~349) assumes DrawerOpen deposit, no writer anywhere; cashier UI has no field
- U1 WPF+Flutter cashier only ONE payment method per sale (backend supports many); no manual discount
- CA1 Customer cart total & coupon preview use price*qty WITHOUT promotions -> coupon min/percent differs from server
- Flutter existing apps: mobile/cashier (no print, camera scan, void, partner withdrawal, prepared, held, manual discount), mobile/admin read-only
