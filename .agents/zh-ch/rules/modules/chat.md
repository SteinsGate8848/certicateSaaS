# Chat 聊天模块

提供类似 Slack 的消息功能，包括一对一私信、群聊、命名频道、讨论串、表情回应、提及和置顶。模块顺序为 `Order = 800`，在 Notifications（750）之后加载，以便先注册通知处理器。

**实体与 DbContext。** `ChatChannel`（支持软删除的聚合）与 `ChannelMember`；`Message`（聚合）及 `MessageAttachment` / `MessageMention` / `MessageReaction`。上下文为 `ChatDbContext : BaseDbContext`，数据库架构为 `chat`。发布 `MentionedInChannelIntegrationEvent`。**功能范围**包括 Channels、Messages（含置顶、编辑、删除和讨论串）、Reactions、Search。完整列表见 `Features/v1/` 或 `/scalar`。

## 注意事项

- **导航集合子实体的 EF 值生成。** `MessageConfiguration` 为附件、提及和回应等子集合设置 `Property(x => x.Id).ValueGeneratedNever()`。领域工厂用 `Guid.CreateVersion7()` 分配 ID。若缺少该配置，EF 会将子实体标记为 `Modified`，执行影响 0 行的 UPDATE，而非 INSERT。详见 `database.md`。
- `ChatDbContext` **最后调用 `base.OnModelCreating`**，确保自动应用租户筛选时已能识别配置好的子实体类型。
- **`ChannelAuthorization`**（`Features/v1/Internal/`）中的 `RequireMember` 对非成员抛出 **NotFound（404）**，避免通过 403 暴露频道是否存在。`RequireAdmin` 抛出 `ForbiddenException`。所有频道和消息处理器都应使用这些检查。
- **通过 `IHubContext<AppHub>` 使用 SignalR**（BuildingBlocks 的共享 Hub），组名为 `channel:{id}`。Hub 从 `Context.User` 读取用户，避免使用 `ICurrentUser`（见 `realtime.md`）。Chat 注册 `IChannelMembershipChecker` / `IUserChannelLookup` 适配器，以便共享 Hub 检查频道组权限。
- SendMessage **按去重后的被提及用户**分别发布 `MentionedInChannelIntegrationEvent`，由 Notifications 消费。
- 私信通过排序后的 `DirectKey`（`"{lo}:{hi}"`）查找或创建会话。**讨论串只支持一层。**
- 聊天附件注册 `ChatChannelFileAccessPolicy`（OwnerType 为 `"ChatChannel"`）。附加和读取文件需要频道成员资格，仅上传者可删除（见 `modules/files.md`）。
