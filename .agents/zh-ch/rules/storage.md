# 存储与文件上传

相关代码位于 `src/BuildingBlocks/Storage/`。处理文件或 Blob 前，请阅读本文。

## `IStorageService`

接口包括 `UploadAsync<T>(FileUploadRequest, FileType, ct)`、`RemoveAsync(path, ct)`、`DownloadAsync`、`ExistsAsync`、`GetSizeAsync`（对象不存在时返回 0）、`GenerateUploadUrlAsync` / `GenerateDownloadUrlAsync`（生成预签名 URL）、`HeadObjectAsync` 和 `BuildPublicUrl(key)→string`。公共 URL 返回字符串，因为本地存储返回的是服务器相对路径。

`CopyAsync(source, destination, ct)` 在服务端复制对象，失败时**抛出异常**（`RemoveAsync` 的行为不同）。移动对象按“复制 → 更新引用 → 删除”执行。配额装饰器对复制计量，因此移动的净变化为零。

## 存储键决定可见性

各部署方式的存储桶策略（Aspire 初始化、Compose 的 `rustfs-init`、Terraform 的 `app_s3_public_read_prefix` 及 CloudFront 读取语句）将匿名 `s3:GetObject` 权限限制在 **`public/*`** 下（`StorageVisibilityRoot`）。
- Files 的键格式为 `{public|private}/tenants/{tenant}/{owner}/{yyyy}/{MM}/{id:N}/{name}`。只有 Files 模块的 `StorageKeyBuilder` 负责生成，禁止手工拼接。
- `S3StorageService.UploadAsync<T>` 始终返回公共 URL，因此写入 `public/uploads/…`。
- 移动对象统一使用 `FileStorageRelocator.ApplyAsync`。它获取文件行锁（PostgreSQL 的 `SELECT … FOR UPDATE`），重新读取记录，再依次复制对象、提交记录和 `FileStorageKeyChangedIntegrationEvent`、删除旧对象。若复制后提交失败，则尽力删除副本并退回对应配额，同时记录日志。只有没有任何记录引用旧对象时才删除它。提交后立即执行首次删除，此后由 Files 的 `DeleteSupersededObjectHandler` 经 Outbox 重试，直到对象消失，防止从 Public 改为 Private 时遗留公开副本。
- 持久化公共 URL 的模块须处理此事件并调用 `ResolveUrl`，它为公共文件返回 API 当前的 `NewPublicUrl`。Catalog（商品图片）和 Identity（头像）已实现此逻辑。
- #1410 之前的键（`tenants/…`、`uploads/…`）没有可见性根前缀。`MigrateLegacyPublicFileKeysJob` 在每次 API 启动时通过 `IJobService` 入队，采用键集分页并由 Hangfire 重试，将公开的 FileAsset 移至 `public/`，旧私有对象保留原位。该作业读取部分索引 `IX_FileAsset_LegacyKey`，迁移完毕后索引为空，重复运行开销很小。`FinalizeUpload` 会尽力迁移升级前生成预签名的上传。此时确认已提交，移动失败仅记录日志并保留旧键，公开文件之后由作业迁移，私有文件留在原位仍安全。旧式 `UploadAsync<T>` 上传的对象（`uploads/…`）**不迁移**。
- `QuotaMeteredStorageService.RemoveAsync` 仅在确认对象确已删除后退回配额，因为底层提供程序可能吞掉删除错误。
- 设置 `Storage:S3:Prefix` 后，键变为 `{Prefix}/public/…`，策略必须相应匹配。前缀的第一段**不得**为 `public` 或 `private`（不区分大小写）。`AddHeroStorage` 通过 `ValidateOnStart` 检查，不符合时启动失败。
- **Local** 提供程序公开 wwwroot 下的所有内容，不执行 `private/` 的访问限制，仅供开发环境使用。

`FileType` 包含 `Image`（5 MB）、`Document` 和 `Pdf`（10 MB）。`FileTypeMetadata.GetRules` 检查扩展名及大小，`UploadAsync` 还会用 `FileSignatures` 检查文件字节是否与扩展名匹配。**始终传递 `CancellationToken`。**

## 路径、存储键与 Content-Type 必须由服务端确定

早期版本曾因客户端路径直接传入 `Path.Combine` 而发生安全事件。API 得以在 IIS 应用程序池身份有权访问的位置写入甚至删除文件。

- **不要在会传入存储层的请求 DTO 中添加路径或键字段**，例如 `TargetPath` 或 `Key`。键由服务端生成：`StorageUploadKeys.NewKey<T>` 用于 `UploadAsync`，Files 使用 `StorageKeyBuilder`。
- **只删除本服务上传的对象。** 保存上传地址的字段也可能保存客户端指定的 URL，例如头像和标志支持外部链接。对已存值调用 `RemoveAsync` 前，用 `StorageUploadKeys.IsUploadOf<T>(value)` 验证。不要对请求传入的值直接调用 `RemoveAsync`。若客户端 URL 符合 `IsUploadOf<T>` 但与当前值不同，应拒绝接受，避免用户借此删除他人的文件。
- **校验客户端图片 URL。** 使用 `ClientImageUrl.IsValid`，只接受 http(s) 或安全的 `/…` 路径，不得含 `..`、`\` 或 `:`。
- **Content-Type 根据扩展名确定**。S3 的 `UploadAsync` 保存映射结果，`RequestUploadUrl` 按该类型签署 PUT，浏览器发送返回的 `RequiredHeaders`。
- `LocalStorageService` 对所有键统一检查路径范围。禁止 `:`（驱动器号、方案名、NTFS 数据流）、空路径段、`.`、`..` 以及结尾的点或空格。仅允许 `uploads/`、`public/`、`private/` 下的键，完整路径必须留在 Web 根目录。越界键按不存在处理，`CopyAsync` 则抛出异常。
- 构造 `Content-Disposition` 时使用 `ContentDispositionHeaderValue`（`FileNameStar`），不要拼接客户端文件名。
- IIS 应用程序池身份对站点目录只授予**只读权限**，只在存储目录授予写权限，防止漏洞导致 `web.config`、`appsettings*.json` 或 DLL 被改写。

## 存储提供程序

`AddHeroStorage(config)` **在注册时**读取 `Storage:Provider`。值为 `"s3"` 时使用 `S3StorageService`，可通过 `ServiceUrl` 和 `ForcePathStyle` 连接 RustFS 等 S3 兼容存储；其他值使用 `LocalStorageService`。启用配额时由 `QuotaMeteredStorageService` 包裹，计入 `StorageBytes`。

`Storage:S3:PresignServiceUrl` 可选，启动时验证为绝对 http(s) URL。通过第二个具名 `IAmazonS3`（`S3StorageService.PresignClientKey`）为该主机签发 PUT/GET URL，实际 I/O 仍使用 `ServiceUrl`。当 API 通过浏览器无法解析的内网地址访问存储时需要此项，例如 Compose 的 `http://rustfs:9000`。测试工厂重新注册 S3 服务时，也必须注册这个带键的客户端（见 `FshWebApplicationFactory`）。

## 预签名上传流程（用户上传优先使用）

大文件应直接传到存储端。Files 模块采用以下流程。
1. `RequestUploadUrl`：服务端验证类别、扩展名和大小，预检配额，返回预签名 PUT URL，并保存 `PendingUpload` 记录。
2. 客户端**直接**上传到存储。
3. `FinalizeUpload`：切换到 `Available` 状态，**在此时扣减配额**，并发布 `FileFinalizedIntegrationEvent`。

本地开发环境没有 S3 存储时使用 `LocalPresignTokenStore`，令牌保存在内存中且只能使用一次。

## 测试注意事项

`AddHeroStorage` 在测试工厂叠加内存配置**之前**读取 `Storage:Provider`，因此会注册 `LocalStorageService`。需要对象存储的集成测试必须**在注册后移除 `IStorageService`、`LocalStorageService`、`S3StorageService` 的服务描述，再重新注册 S3 服务**并指向 RustFS 容器（见 `FshWebApplicationFactory`）。详见 `integration-testing.md`。
