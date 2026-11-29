# Tickets 工单模块

管理支持工单的生命周期和评论，模块顺序为 `Order = 700`。

**实体与 DbContext。** `Ticket`（支持软删除、包含状态机的聚合）与 `TicketComment`，上下文为 `TicketsDbContext`。`TicketStatus` / `TicketPriority` 枚举位于 Contracts，领域事件仅内部使用。**功能范围**包括 Create、Assign、Resolve、Reopen、Restore、AddComment、ListComments、GetById、Search、ListTrashed。完整列表见 `Features/v1/` 或 `/scalar`。

## 注意事项

- **状态机**（`Domain/Ticket.cs`）按 `Open → InProgress → Resolved → Closed` 转换。非法转换抛出 **`CustomException`，状态码为 `HttpStatusCode.Conflict`（409）**，不使用通用 400。分配负责人会自动开始处理（Open → InProgress）；取消 InProgress 工单的分配会退回 Open；创建时已分配负责人则直接进入 InProgress。Closed 工单重新打开前禁止评论或解决。所有状态转换检查均应放在聚合内。
- 软删除、恢复和回收站沿用 Catalog 的做法，使用带筛选条件的唯一索引，详见 `modules/catalog.md`。
- 端点直接挂在 `api/v{version}` 路由组下，不附加 `/tickets` 子路径。字面量路由先于 `{ticketId:guid}` 注册。
