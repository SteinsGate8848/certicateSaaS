# Identity 身份模块

负责身份认证（JWT 与 ASP.NET Identity）、用户、角色、权限、会话、身份模拟和双因素认证（2FA）。

## 服务结构

`IUserService` 是一个**外观服务**，将操作委派给职责单一的专用服务。需要调整行为时，修改对应的专用服务。

| 接口 | 职责 |
|---|---|
| `IUserRegistrationService` | 注册、根据外部身份主体创建用户、确认邮箱或手机号 |
| `IUserProfileService` | 获取、列出和统计用户，更新资料和头像，检查是否存在 |
| `IUserStatusService` | 启用或停用用户（`DeleteAsync` 表示停用），审计状态切换 |
| `IUserRoleService` | 分配角色、保护管理员角色 |
| `IUserPasswordService` | 忘记、重置和修改密码，处理密码历史与到期 |
| `IUserPermissionService` | 计算有效权限、使缓存失效 |

`ChangePassword` / `Update` / `Delete` 等操作依次经过外观服务、专用服务和 EF/UserManager。接口上的 `CancellationToken` 声明为 `= default`，并传给底层 EF 调用。`UserManager` / `RoleManager` 没有接受取消令牌的重载，仅调用它们的私有辅助方法不接收令牌。

## 权限检查中容易忽略的问题

`RequiredPermissionAttribute` 实现 `FSH.Framework.Shared.Identity.Authorization.IRequiredPermissionMetadata`。**不要引入重复的 `IRequiredPermissionMetadata`**，否则整个应用的**所有** `.RequirePermission()` 权限检查都会静默失效。权限常量放在 `Shared/Identity/*Permissions.cs`。

## 后台托管服务

- `RolePermissionSyncHostedService` 尽力同步权限目录。循环捕获 `Exception` 时会过滤掉 `OperationCanceledException`，记录错误并继续。对于内置的 `Basic` 和 `Admin`，目录是权威来源：补充缺少的权限，同时**移除已撤销的权限**。根租户的 `Admin` 保留 `Root` 权限，每次移除都会写日志。仅加载部分模块的宿主可设置 `PermissionSyncOptions:RemoveRevoked=false`，让同步只添加权限。自定义角色不受影响。
- `SessionCleanupHostedService` 每小时清理过期会话，先单独捕获取消异常。

编写后台循环时沿用此模式：保持服务运行，记录错误上下文，允许取消信号传播。详见 `api-conventions.md`。

## 令牌与会话

登录调用 `POST /api/v1/identity/token/issue`，请求头 `X-FSH-App` 用于限定运营端和租户端边界。刷新令牌调用 `POST /api/v1/identity/token/refresh`，并交叉核对主体。登录期间尽力写入会话记录，失败时记录警告，仍允许登录。禁止降级或停用最后一位管理员以及根租户的种子管理员，检查位于 `UserRoleService` / `UserStatusService`。

## 测试

`Identity.Tests` 是规模最大的单元测试套件。验证 `CancellationToken` 的转发时，应断言传入的具体令牌，详见 `testing.md`。
