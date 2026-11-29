# Files 文件模块

通过预签名 URL 管理文件的上传、确认、访问和删除，供商品图片、聊天附件和头像共用。模块顺序为 `Order = 350`，先于使用文件的模块加载。

**实体与 DbContext。** `FileAsset` 是支持软删除的聚合，状态为 `PendingUpload → Available | Quarantined`，包含 `Visibility`（Public/Private）和 `ScanStatus`。上下文为 `FilesDbContext`，发布 `FileFinalizedIntegrationEvent`。**功能范围**包括 RequestUploadUrl、FinalizeUpload、GetFileDownloadUrl/Metadata、ChangeVisibility、Delete/Restore、ListMy/Shared/Trashed。每小时清理孤立文件，每天清理已删除文件。完整列表见 `Features/v1/` 或 `/scalar`。存储机制见 `storage.md`。

## 注意事项

- **预签名上传流程。** 文件内容不经过 API。RequestUploadUrl 校验类别、扩展名及大小，**预检**配额并写入 `PendingUpload`。客户端直接上传到存储端。**FinalizeUpload 才扣减配额**，并将状态变为 Available 或 Quarantined。
- **`FileAccessPolicyRegistry`** 按 **OwnerType** 解析 `IFileAccessPolicy`。类型名不区分大小写，**默认拒绝**未知类型。重复注册时**最后一次生效**，便于测试替换。各所有者模块在自身的 `ConfigureServices` 注册策略，Catalog 和 Tickets 在 Files 之后加载。Files 提供 `DefaultUploaderOnlyPolicy`，适用于内置 OwnerType `"MyFiles"` 和 `"User"`。
- **可见性体现在存储键中**（`public/…` / `private/…`，只通过 `StorageKeyBuilder` 构建）。变更可见性时由 `FileStorageRelocator` 移动对象，并发布 `FileStorageKeyChangedIntegrationEvent`。存有 FileAsset 公共 URL 的模块必须处理该事件。`MigrateLegacyPublicFileKeysJob` 在每次启动时入队，负责移动 #1410 之前的公开文件。详见 `storage.md`。
- `CanChangeVisibilityAsync` 默认沿用删除规则，仅限上传者。与领域绑定的文件（如商品图片）可覆盖此规则，禁止切换可见性。
- 租户范围由 `BaseDbContext` 隐式限定，`FileAsset` 不必显式声明 `TenantId`。

为新的所有者类型支持上传时，实现 `IFileAccessPolicy` 并在所属模块注册，再在 RequestUploadUrl 中使用该 OwnerType。
