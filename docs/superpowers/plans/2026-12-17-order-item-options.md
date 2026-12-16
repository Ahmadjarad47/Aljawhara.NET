# Order Item Options Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Orders keep the product option the customer chose (colour, size), charge that option's price from the database, and show it everywhere an order is shown.

**Architecture:** The backend (`Aljawhara.NET`, branch `feature/order-item-options` in worktree `D:\FreeLance\Ecom.taani\after\.worktrees\order-options`) resolves each cart line's choices against the product's real option groups inside `OrderService.CreateOrderAsync`, and stores a text snapshot plus ids on `OrderItems`. The front end (`Aljawhara`, `D:\FreeLance\Ecom.taani\front\Aljawhara`, branch `main`) uses one shared function with the same rules to price product-page choices and to refresh saved cart lines from the catalog. The backend ships first; the front end follows in the same sitting.

**Tech Stack:** .NET 10, EF Core + Npgsql (PostgreSQL), xUnit v3; Angular 20 (standalone, signals, zoneless), Karma/Jasmine.

**Spec:** `docs/superpowers/specs/2026-12-17-order-item-options-design.md` (same worktree).

## Global Constraints

- **Real option group:** a non-deleted `ProductVariant` with more than one non-deleted value. Every other group is ignored everywhere: server, product page, cart, and the admin minimum price.
- **Price:** the chosen value's price in the first real group that has a choice (lowest `variantId`); otherwise `product.newPrice`. The client `Price` is never trusted.
- **Bad choice:** `OPTION_UNAVAILABLE`. It applies when a value is not in its group, is deleted, or belongs to a group of another product.
- **Snapshot formats:**
  - `OptionsText`: `"{NameAr}: {ValueAr}"`, joined with `" · "`; if `NameAr` or `ValueAr` is empty, the English one is used.
  - `OptionValueIds`: `"{variantId}:{valueId}"`, joined with `"|"`, ordered by `variantId`.
  - Both are `""` when there are no choices.
- **Line display name:** `Name` when `OptionsText` is empty, otherwise `"{Name} ({OptionsText})"`.
- **Commits:** no `Co-Authored-By` or any Claude attribution in commits (owner's rule).
- **Running front-end tests:** run `npx ng test` from PowerShell, not chained after other commands in bash (bash returns 127). If `ng build` crashes on Node 26, set `NG_BUILD_PARALLEL_TS=0`.
- **Backend tests:** need `ECOM_TEST_POSTGRES`. Start a throwaway server:
  ```
  docker run -d --rm --name ecom-test-pg -e POSTGRES_PASSWORD=test -p 55432:5432 postgres:17
  ```
  and set `ECOM_TEST_POSTGRES="Host=localhost;Port=55432;Username=postgres;Password=test"`.

## Review Focus

1. **A cart line repeating the same product and choice, split across two lines,** must merge into one line, not two. Test in Task 2: `Same_choice_on_two_lines_merges`.
2. **Choices sent as JSON object keys** (`{"62": 79}`, string keys) must bind to `Dictionary<int,int>`. Test in Task 2: `Choices_bind_from_json_string_keys`.
3. **A product with real groups but no choice sent** must still check out at `newPrice` with empty `OptionsText`. Test in Task 2: `Line_without_choice_is_charged_product_price`.
4. **Editing an option's text in admin** must keep its id, so carts and old orders still resolve it. Test in Task 4: `Update_keeps_ids_and_removes_dropped_values`.
5. **A saved cart whose product was deleted** (404 from `GET Products/{id}`) must block checkout, not crash the cart page. Test in Task 7: `marks a line whose product is gone`.

---

## Backend (`Aljawhara.NET`)

### Task 1: Order test project with a Postgres fixture

**Files:**
- Create: `tests/Ecom.Orders.Tests/Ecom.Orders.Tests.csproj`. Same packages as `tests/Ecom.Products.Tests` on branch `feature/product-price-sort` (`git show feature/product-price-sort:tests/Ecom.Products.Tests/Ecom.Products.Tests.csproj`), plus a `ProjectReference` to `../../Ecom.Application/Ecom.Application.csproj`.
- Create: `tests/Ecom.Orders.Tests/AssemblyInfo.cs` and `GlobalUsings.cs`, copied from that project.
- Create: `tests/Ecom.Orders.Tests/PostgresTestDatabase.cs`, copied from that project; namespace `Ecom.Orders.Tests`.
- Create: `tests/Ecom.Orders.Tests/OrderTestBed.cs`.
- Test: `tests/Ecom.Orders.Tests/OrderOptionTests.cs`.

**Interfaces:**
- **Produces:** `sealed class OrderTestBed : IAsyncDisposable` with:
  - `static Task<OrderTestBed> CreateAsync()`: creates a uniquely named database with `EnsureCreatedAsync`.
  - `EcomDbContext NewContext()`.
  - `Task<Product> AddProductAsync(decimal newPrice, int stock, params (string NameAr, (string ValueAr, decimal Price)[] Values)[] groups)`: saves a product with its option groups.
  - `OrderService NewOrderService(EcomDbContext db)`: built from real `UnitOfWork(db, new MemoryCache(new MemoryCacheOptions()))`, `TestMapper` (`new MapperConfiguration(c => c.AddProfile<MappingProfile>(), NullLoggerFactory.Instance).CreateMapper()`), `new CouponService(uow, mapper)`, `new ShippingService(db)`, and `new ProductService(uow, mapper, null!, null!)`. That last one is safe because only `ReduceProductStockAsync` and `UpdateProductAsync` are used, and they touch neither images nor users. `ITransactionService` comes from a `DispatchProxy` stub that throws if called.
  - `static OrderCreateDto CodOrder(params OrderItemCreateDto[] items)`: guest, `PaymentMethod.Cod`, Kuwait address with a valid phone (`"+96550000000"`).
  - The product needs a `SubCategory` row (and a `Category`). The seed creates one.

- [ ] **Step 1:** Write `Cod_order_for_plain_product_charges_new_price`. A product with `newPrice` 2.500 and no groups; order 2. Assert one `OrderItems` row with `Price == 2.500m`, `Quantity == 2`, and `Order.Subtotal == 5.000m`.
- [ ] **Step 2:** Run
  ```
  dotnet test tests/Ecom.Orders.Tests
  ```
  Expected: PASS. This proves the harness against today's code. If shipping rules make the order fail, seed one `ShippingSettings` row the way `ShippingService` needs.
- [ ] **Step 3:** Commit: `tests: order test project with Postgres fixture`.

### Task 2: Resolve options when creating an order

**Files:**
- Modify: `Ecom.Domain/Entity/OrderItem.cs`. Add `string OptionsText = ""` and `string OptionValueIds = ""`, both `[MaxLength(500)]` or the Fluent equivalent in `EcomDbContext`, matching how `Name` is configured.
- Modify: `Ecom.Application/DTOs/Order/OrderItemDto.cs`.
  - `OrderItemCreateDto`: add `public Dictionary<int, int>? SelectedVariants { get; set; }`.
  - `OrderItemDto`: add `public string OptionsText { get; set; } = "";`.
- Create: `Ecom.Application/Services/OrderLineOptions.cs`.
- Create: `Ecom.Application/Services/OrderOptionUnavailableException.cs`.
- Modify: `Ecom.Application/Services/OrderService.cs`: `CreateOrderAsync` (the item loop near "normalizedItems") and `ComputeCheckoutRequestHash`.
- Test: `tests/Ecom.Orders.Tests/OrderOptionTests.cs`, plus `OrderLineOptionsTests.cs` (pure, no DB).

**Interfaces:**
- **Produces:**
  - `public sealed class OrderOptionUnavailableException(int productId) : ArgumentException` with message `"OPTION_UNAVAILABLE"` and a `ProductId` property.
  - `public sealed record ResolvedLine(decimal Price, string OptionsText, string OptionValueIds, IReadOnlyDictionary<int,int> Choices)`.
  - `public static class OrderLineOptions` with:
    - `static ResolvedLine Resolve(Product product, IReadOnlyDictionary<int,int>? requested)`: applies the Global Constraints rules. `product.Variants` must be loaded with `Values`. Throws `OrderOptionUnavailableException`.
    - `static string DisplayName(string name, string optionsText)`.
- **Load the product with its groups:**
  ```
  ecomDb.Products.Include(p => p.Variants.Where(v => !v.IsDeleted)).ThenInclude(v => v.Values.Where(x => !x.IsDeleted))
  ```
  This replaces `_unitOfWork.Products.GetByIdAsync`.
- **Grouping key:** `(ProductId, OptionValueIds)`, ordered by `ProductId` then `OptionValueIds`.
- **Stock and reservation, once per product:**
  - The pre-check compares the summed quantity against `TotalInStock`.
  - After `SaveChangesAsync` of the order, call `ReduceProductStockAsync(productId, sum)` and add one `InventoryReservation(productId, sum)` per product.
  - Then add every `OrderItem`, with `Name = product.Title` and the `OptionsText` and `OptionValueIds` from `Resolve`.
- **Hash:** the `Items` element in `ComputeCheckoutRequestHash` becomes `{ ProductId, Options = <OptionValueIds after Resolve>, Quantity }`.
  - The hash runs before products load, so normalise the raw choices instead: sort by key, format as `"k:v"`, join with `"|"`.
  - Document in a comment that this is the raw (unfiltered) form.

- [ ] **Step 1:** Write the pure `OrderLineOptionsTests` (build `Product` objects in memory):
  - `No_groups_returns_new_price`: price 1.25, text `""`.
  - `Single_value_group_is_ignored`: group "." 1.000 on a 6.750 product, choice sent, gives 6.750 and text `""`.
  - `Real_group_choice_sets_price_and_text`: sizes 0.25 / 3.75, choose 3.75; expect `Price 3.75m`, `OptionsText "القياس: 28×40"`, `OptionValueIds "{gid}:{vid}"`.
  - `Two_real_groups_use_first_group_price`: group ids 5 (price 2) and 9 (price 7), both chosen, gives 2; text joined with `" · "` in id order.
  - `Value_from_other_group_throws` and `Unknown_group_throws` (`OrderOptionUnavailableException` with `ProductId`).
  - `English_names_fill_empty_arabic`.
- [ ] **Step 2:** Write the DB tests in `OrderOptionTests`:
  - `Option_price_is_charged_not_client_price`: client `Price = 0.001`, option 3.75, gives a row at 3.75.
  - `Two_colours_make_two_lines_and_one_reservation`: 3 red and 1 black, gives 2 `OrderItems`, 1 `InventoryReservations` row with `Quantity 4`, and stock reduced by 4.
  - `Same_choice_on_two_lines_merges`: two red lines (2 and 1) give one row with `Quantity 3`.
  - `Line_without_choice_is_charged_product_price`.
  - `Stock_is_checked_on_the_product_total`: stock 3, red 2 and black 2, gives `ArgumentException` and no order saved.
  - `Bad_choice_is_rejected_with_product_id`.
  - `Choices_bind_from_json_string_keys`: `JsonSerializer.Deserialize<OrderItemCreateDto>("{\"productId\":1,\"quantity\":1,\"selectedVariants\":{\"62\":79}}", new JsonSerializerOptions(JsonSerializerDefaults.Web))` gives `SelectedVariants[62] == 79`.
  - `Request_hash_changes_with_choice`: the same idempotency key with a different choice returns the existing hash-conflict behaviour (whatever `CreateOrderAsync` does today on a request-hash mismatch; assert that same behaviour).
- [ ] **Step 3:** Run
  ```
  dotnet test tests/Ecom.Orders.Tests
  ```
  Expected: compile errors or FAIL.
- [ ] **Step 4:** Implement the interfaces above.
- [ ] **Step 5:** Run the tests again. Expected: all PASS, including Task 1's.
- [ ] **Step 6:** Commit: `orders: charge and keep the chosen product option`.

### Task 3: Migration, API error and where the option shows

**Files:**
- Create: the migration in `Ecom.Infrastructure/PostgreSqlMigrations`:
  ```
  ConnectionStrings__DefaultConnection="$ECOM_TEST_POSTGRES;Database=ecom_design" dotnet ef migrations add OrderItemOptions --project Ecom.Infrastructure --startup-project Ecom.Infrastructure --output-dir PostgreSqlMigrations --namespace Ecom.Infrastructure.PostgreSqlMigrations
  ```
  The migration must only add two `text`/`varchar(500)` columns with `defaultValue: ""`. Delete anything else it generates and investigate.
- Modify: `Ecom.API/Controllers/OrdersController.cs` (`CreateOrder`). Add a `catch (OrderOptionUnavailableException ex)` before the `ArgumentException` catch, returning
  ```
  BadRequest(new { code = "OPTION_UNAVAILABLE", productId = ex.ProductId, message = "OPTION_UNAVAILABLE" })
  ```
- Modify: `Ecom.Application/Mappings/MappingProfile.cs`. `OrderItem → OrderItemDto` carries `OptionsText`.
- Modify, using `OrderLineOptions.DisplayName(i.Name, i.OptionsText)` wherever a line name is shown:
  - `Ecom.Application/Telegram/TelegramOrderNotificationService.cs` (the `InvoiceLine(...)` name).
  - `Ecom.Application/Services/EmailService.cs` (the HTML item rows and the text list).
  - `Ecom.Application/Payments/SadadInvoiceGateway.cs` (`["name"]`).
  - `Ecom.Infrastructure/Invoices/InvoicePdfRenderer.cs`, if it reads items directly and not through `InvoiceLine`.
- Test: `tests/Ecom.Orders.Tests/OrderOptionTests.cs`.

- [ ] **Step 1:** Write `Order_dto_carries_options_text`: create an order with a colour, call `OrderService.GetOrderByIdAsync`, and assert `Items[0].OptionsText == "اللون: احمر"`.
- [ ] **Step 2:** Write `Migration_adds_only_the_two_columns`: a database migrated with `MigrateAsync()` (not `EnsureCreated`) has `OrderItems.OptionsText` and `OptionValueIds` (query `information_schema.columns`), and `context.Database.GetPendingMigrationsAsync()` is empty.
- [ ] **Step 3:** Run them. Expected: FAIL.
- [ ] **Step 4:** Create the migration and make the changes listed above.
- [ ] **Step 5:** Run all tests. Expected: PASS. Then run `dotnet build Ecom.API` with no new warnings.
- [ ] **Step 6:** Commit: `orders: migration, OPTION_UNAVAILABLE response, option shown on invoice, Telegram, email, Sadad`.

### Task 4: Admin product save keeps option ids

**Files:**
- Modify: `Ecom.Application/Services/ProductService.cs`. Replace the `Variants.Clear()` blocks in `UpdateProductAsync` and `UpdateProductWithFilesAsync` with one private method:
  ```
  SyncVariants(Product existing, IReadOnlyList<ProductVariantUpdateDto>? dtos)
  ```
  - A group or value whose `Id` matches an existing one is updated in place (`Name`, `NameAr`, `Value`, `ValueAr`, `Price`).
  - One with a null or unknown `Id` is added.
  - An existing one not present is removed from its collection. That deletes it, through the cascade with a required FK.
  - The loader is `GetProductWithDetailsForUpdateAsync`; check that it includes `Variants.Values`.
- Test: `tests/Ecom.Orders.Tests/ProductVariantSyncTests.cs`.

- [ ] **Step 1:** Write `Update_keeps_ids_and_removes_dropped_values`:
  - Product with "اللون" red/black/green.
  - `UpdateProductAsync` sends red renamed to "أحمر غامق" (same id), black unchanged, green omitted, and a new value yellow (null id).
  - Assert:
    - red and black keep their ids, and red has the new text;
    - green is gone from the DB;
    - yellow exists with a new id;
    - the group id is unchanged.
- [ ] **Step 2:** Run it. Expected: FAIL (the ids change today).
- [ ] **Step 3:** Implement `SyncVariants` and use it in both update methods.
- [ ] **Step 4:** Run all tests. Expected: PASS.
- [ ] **Step 5:** Commit: `products: keep option ids when an admin saves a product`.

### Task 5: Ship the backend

- [ ] **Step 1:** Run the full test project. Run `dotnet build` on the solution. Both clean.
- [ ] **Step 2:** Merge `feature/order-item-options` into `master` and push. This deploys via `.github/workflows/deploy.yml`; migrations run at start-up.
- [ ] **Step 3:** Watch the run with `gh run watch <id> --exit-status`.
- [ ] **Step 4:** Check the column exists on production (read-only):
  ```
  ssh root@72.61.187.165 "sudo -u postgres psql -d ecom_prod -c \"select column_name from information_schema.columns where table_name='OrderItems' and column_name in ('OptionsText','OptionValueIds')\""
  ```
  Expected: 2 rows.
- [ ] **Step 5:** Check the API is healthy: `curl -s https://api.aljawharaplus.com/api/Products/199` returns 200.

## Front end (`Aljawhara`)

### Task 6: One shared option rule, used by the product page

**Files:**
- Create: `src/app/core/cart/product-options.ts`.
- Modify: `src/app/home/product-detail/product-detail.ts` and `.html`.
- Modify: `src/app/Models/order.ts`. `OrderItemCreateDto` gets `optionsText?: string`; `CartItem` gets `problem?: 'option-gone' | 'product-gone'`.
- Test: `src/app/core/cart/product-options.spec.ts` and `src/app/home/product-detail/product-detail.spec.ts`.

**Interfaces:**
- **Produces:**
  - `export function realOptionGroups(product: ProductDto): ProductVariantDto[]`.
  - `export function resolveLine(product: ProductDto, choices: Record<number, number> | undefined, lang: 'ar' | 'en' = 'ar'): { price: number; optionsText: string; ok: boolean }`.
    - Same rules as the server.
    - `ok` is false when a choice points to a real group but the value is missing or deleted.
    - `optionsText` always uses Arabic names with English as fallback, the same as the server; `lang` is only for display elsewhere.
- **Product page:**
  - `price` computed becomes `resolveLine(product, choices()).price`.
  - `oldPrice` returns 0 when `price() !== product.newPrice`.
  - `addToCart` sends `price` and `optionsText` from `resolveLine`.
  - The component's `options` computed uses `realOptionGroups`.

- [ ] **Step 1:** Write `product-options.spec.ts` with cases mirroring the backend pure tests (no groups, single-value ignored, size 3.75 with text `"القياس: 28×40"`, two groups use the first, bad value gives `ok: false`).
- [ ] **Step 2:** Update the product-detail spec:
  - Replace the expectation that the price stays 1.250 with `price follows the chosen option`. Sizes 0.25 / 3.75: choose the second, `.pd-price b` shows `3.750`, `.pd-price s` is absent, and after add the cart line has `price: 3.75` and `optionsText: 'القياس: 28×40'`.
  - Keep the single-value-hidden case.
- [ ] **Step 3:** Run
  ```
  npx ng test --watch=false --include=src/app/core/cart/product-options.spec.ts --include=src/app/home/product-detail/product-detail.spec.ts --browsers=ChromeHeadless
  ```
  Expected: FAIL.
- [ ] **Step 4:** Implement. Run again. Expected: PASS.
- [ ] **Step 5:** Commit: `product page: price follows the chosen option`.

### Task 7: Refresh saved cart lines from the catalog

**Files:**
- Modify: `src/app/core/service/cart-service.ts`.
- Create: `src/app/core/cart/cart-refresh.ts`.
- Modify: `src/app/core/components/cart/cart.ts` and `.html`. Show `optionsText` instead of "N خيارات", and show line problems and the price-change notice. Disable the checkout button while any line has `problem`.
- Modify: `src/app/core/stepper/review-step/*` (run the refresh on init and block "next" while a problem exists).
- Modify: `src/app/core/stepper/payment-timing-step/payment-timing-step.ts`. In the `catch`, an `HttpErrorResponse` whose `error.code === 'OPTION_UNAVAILABLE'` sets the error to `t('optionUnavailable')` with the product name from the cart (Arabic `'تغيّر خيار "{name}". افتح السلة واختره من جديد.'` / English `'An option of "{name}" changed. Open the cart and choose it again.'`).
- Test: `src/app/core/cart/cart-refresh.spec.ts`, and add to the payment-timing-step spec if one exists, otherwise create it.

**Interfaces:**
- **Consumes:** `resolveLine`, `ProductService.getProductById(id): Observable<ProductDto>`.
- **Produces:**
  - `CartService.applyCatalog(products: ReadonlyMap<number, ProductDto | null>): string[]`. It updates each line's `price`, `optionsText` and `problem`, saves, and returns the names of lines whose price changed. `null` means the product is gone, which sets `problem: 'product-gone'`.
  - `@Injectable({ providedIn: 'root' }) class CartRefresh` with `refresh(): Promise<{ changed: string[]; hasProblems: boolean }>`. It fetches each distinct `productId` once; a 404 maps to `null`, and other errors leave the line untouched.

- [ ] **Step 1:** Write `cart-refresh.spec.ts`:
  - `updates a stale price and reports it`: a saved line has the 28×40 choice at 0.25, and the catalog says 3.75, so the line price becomes 3.75 and `changed` contains the name.
  - `marks a line whose option is gone`: the saved value id is absent, so `problem 'option-gone'` and `hasProblems true`.
  - `marks a line whose product is gone`: a 404 gives `problem 'product-gone'`.
  - `leaves lines alone on a network error`.
  - `drops choices for single-value groups without a problem`.
- [ ] **Step 2:** Add the payment-timing-step test `shows which product's option changed`: a 400 with `{ code: 'OPTION_UNAVAILABLE', productId: 104 }` leads to an error text containing the cart line's name.
- [ ] **Step 3:** Run these specs. Expected: FAIL.
- [ ] **Step 4:** Implement. Run again. Expected: PASS.
- [ ] **Step 5:** Commit: `cart: refresh saved lines from the catalog and name the changed option`.

### Task 8: Option shown on order pages; admin minimum price uses real groups only

**Files:**
- Modify: the order item model used by `src/app/admin/order/order.html` and `src/app/user/dashboard/user-order/user-order.html`. Add `optionsText?: string`.
- Modify: `src/app/admin/order/order.html` (around `{{item.name}}`, line ~615) and `src/app/user/dashboard/user-order/user-order.html` (around `<h4>{{ item.name }}</h4>`, line ~324). Add `@if (item.optionsText) { <small class="...">{{ item.optionsText }}</small> }`.
- Modify: `src/app/admin/product/product.ts` (line ~418). `newPrice = min(...)` only over groups with more than one value; with no real group, `newPrice` is left as typed.
- Test: `src/app/admin/product/product.spec.ts`; add to the user-order spec if present.

- [ ] **Step 1:** Write `keeps the typed price when the only option group has one value`: group "." at 1.000, product typed 6.750, after the save-validation path `newPrice` stays 6.750. Also write `uses the cheapest real option`: sizes 0.25 / 3.75 gives 0.25.
- [ ] **Step 2:** Run. Expected: the first FAILS.
- [ ] **Step 3:** Implement both changes. Run all front-end tests:
  ```
  npx ng test --watch=false --browsers=ChromeHeadless
  ```
  Expected: all pass. Then `ng build` with `NG_BUILD_PARALLEL_TS=0`, with no new budget warnings.
- [ ] **Step 4:** Commit: `orders: show the chosen option; admin price ignores single-value groups`.

### Task 9: Ship the front end

- [ ] **Step 1:** Browser check with real data (`tmp/fixtures/pd/198.json` injected as in earlier sessions):
  - Choose 28×40: the page shows 3.750.
  - Add it: the cart shows "القياس: 28×40 سم - رقم 11" and 3.750.
  - Edit `localStorage.cart_items` to an unknown value id, reload the cart: the line is marked and the checkout button is disabled.
- [ ] **Step 2:** Push `main` and watch the deploy. Rerun failed jobs once if the static-page prerender flakes.
- [ ] **Step 3:** On the live site, open `/product/198`, choose 28×40, and check the price and cart line. Do not place a real order.
- [ ] **Step 4:** Give the user the 23 products with single-value groups (ids from `tmp/fixtures/pd`), for cleanup in admin.
