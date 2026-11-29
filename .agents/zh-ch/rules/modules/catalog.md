# Catalog 商品目录模块

管理商品、树形分类和品牌，支持软删除、恢复、回收站及搜索。模块顺序为 `Order = 600`。实现**软删除和图片功能**时，可参考本模块。

**实体与 DbContext。** `Product`（支持软删除的聚合）及 `ProductImage`、`Brand`、`Category`（自引用树）、`Money`（自有值对象），上下文为 `CatalogDbContext`。领域事件（`ProductCreated` / `PriceChanged` / `StockAdjusted`）仅在模块**内部**使用。**功能范围**包括 Products（含价格、库存和图片）、Categories（含分类树）和 Brands，均有 Create/Update/Delete/Search/ListTrashed/Restore。完整列表见 `Features/v1/` 或 `/scalar`。

## 注意事项与可复用的做法

- **软删除、恢复及回收站列表**是标准做法。唯一索引通过 **`"IsDeleted" = FALSE`** 筛选，SKU/Slug 只需在租户内未删除的记录中唯一。已删除的 SKU 可以重用。支持软删除的唯一字段都应沿用此模式。
- **导航子实体的 EF 值生成。** `ProductImageConfiguration` 设置 `Id.ValueGeneratedNever()`。Chat 中也有相同问题，参见 `database.md`。
- **只能有一张缩略图的约束由聚合保证。** Postgres 不可延迟的部分唯一索引无法处理同一事务中先撤销、再指定缩略图的顺序。此类不变量应在领域层维护。
- 通过 Files 模块为商品图片注册 `ProductFileAccessPolicy`，OwnerType 为 `"Product"`。
- 注册路由时，字面量路径段（`/trash`、`/tree`、`/restore`）必须**先于** `/{id:guid}` 这类参数路由。
