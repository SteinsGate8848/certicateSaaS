# 本地化（i18n）

公共实现位于 `src/BuildingBlocks/Core/Localization/`，各模块另有 `Localization/` 目录。添加用户可见的异常、验证或 API 错误消息前，请阅读本文。**客户端的语言和区域设置决定显示哪种文字。API 的数字和日期格式保持固定。**

## 区域性协商（已注册）

`AddHeroLocalization()` 和 `UseHeroLocalization()`（`BuildingBlocks/Web/Localization/`）按以下优先顺序确定请求的 **UI 区域性**：查询参数 `?culture=` → JWT 声明 `locale`（`UserLocaleRequestCultureProvider`）→ `Accept-Language` 请求头 → 配置的默认值 → `en-US`。支持的标签见 `SupportedCultures.Tags`。端点及异常处理器运行前已设好区域性，下游解析的 `IStringLocalizer` 会自动使用它。

**只有 `CultureInfo.CurrentUICulture` 随请求变化，`CurrentCulture` 始终使用固定区域性。** 返回 JSON 的 API 不应随请求改变 `ToString()`、`Parse()` 或插值的格式，两个 React 应用都在展示层格式化。`RequestLocalizationMiddleware` 会同时设置两种区域性，因此需显式固定格式化用的那一个：`DefaultRequestCulture` 使用 `(InvariantCulture, configured default)`，同时将 `SupportedCultures` 设为 `null`，让中间件跳过区域性筛选。不要添加 `AddSupportedCultures(...)`，否则 `Formatting_culture_stays_invariant_while_ui_culture_negotiates` 会失败。

`SupportedCultures.Tags` **只接受具体区域标签**。请求传入不带地区的 `pt` 或不支持的变体（如 `pt-PT`）时，会使用配置的默认值，以免返回未经翻译的语言。两个 React 应用在调用 API 前会将变体映射为受支持标签（`CANON`，见 `clients/*/src/i18n.ts`），因此不受影响。自定义客户端传入 `pt` 则得到默认语言。新增语言时，把具体标签添加到 `Tags`，为每份资源增加 `*.{tag}.resx`，在两个应用中添加 JSON 语言资源。若该语言之前被归入其他标签，还要从 `CANON` 移除对应映射。

## 资源目录：公共资源与模块资源各有标记类型

- **Core（`SharedResources`）** 存放通用及跨模块消息，包括 ProblemDetails 标题（`Error.*`）、跨模块错误（`Error.TenantContextRequired`、`Error.NoCurrentUser` 等）及公共验证消息（`Validation.*`）。
- **模块资源（`<Module>Resources`）** 存放该模块的领域消息。标记类型文件位于 `src/Modules/<Module>/Modules.<Module>/Localization/<Module>Resources.cs`（声明为 `public sealed class <Module>Resources;`），同目录下放置 `<Module>Resources.resx`（中性资源，内容为 en-US）和可选的 `<Module>Resources.pt-BR.resx`。因 `ResourcesPath = ""` 表示同目录，resx 清单名须与标记类型的完整名称相同。

资源目录按**具体**区域性命名（使用 `.pt-BR`，不要用中性标签 `.pt`），与前端资源目录一致。无后缀的 `.resx` 存放 en-US，也是最终回退资源。

领域消息键按 `Error.<Module>.<Case>` 命名（如 `Catalog.ProductNotFound`），Core 使用 `Error.<CrossCutting>` / `Validation.<Case>`，采用 PascalCase。占位符写作 `{0}`、`{1}`，由本地化器通过 `string.Format` 格式化。前端使用的 `{{name}}` 不适用于此处。

**占位符参数不应依赖区域性。** 本地化器的索引器调用 `string.Format`，使用固定的 `CurrentCulture`。可传 `int`、`long`、`string` 或枚举；不要传 `double`、`decimal`、`DateTime` 或 `TimeSpan.TotalX`，否则分隔符可能与读者习惯不符。概念上是整数的数量应在源头就用 `int`，无须在调用处转换（参见 `GetAuditsQueryHandler.MaxWindowDays` 及相邻的 `MaxWindow`）。金额和日期应放入结构化响应字段，由客户端格式化。

## 异常：在响应边界本地化，日志保留英文

抛出异常时将**英文消息**写入 `Exception.Message`，供日志和回退使用。通过 `.Localized(...)` 为任意 `CustomException` 子类附加资源键。**不要**在抛出异常的位置预先翻译消息。

```csharp
// 领域消息使用模块资源（标记类型指定资源目录）
throw new NotFoundException($"Product {id} not found.")
    .Localized<CatalogResources>("Catalog.ProductNotFound", id);

// 跨模块通用消息使用 Core 资源（无类型参数即 SharedResources）
throw new UnauthorizedException("Tenant context is required.")
    .Localized("Error.TenantContextRequired");
```

`.Localized` 返回同一实例，因此 `throw` 保留异常子类型及其状态码。参数为 `params object[]`。传列表时先合并成字符串（`string.Join(", ", ids)`），因为传入 `string[]` 会被当作整个参数数组，只有第一项会填入 `{0}`。不要传 `null` 数组。`MessageKey`、`MessageArgs` 和 `ResourceSource` 均有私有 setter，只能通过 `.Localized` 设置。BCL 包装类型（`LocalizedKeyNotFoundException`、`LocalizedUnauthorizedAccessException`）不继承 `CustomException`，仍使用 `{ MessageKey = …, ResourceSource = … }` 初始化器。

`GlobalExceptionHandler` 按状态码解析 `Title`，并在请求语言下解析 `Detail`（使用 `MessageKey` 和 `ResourceSource`）。回退值为 `Exception.Message`，键缺失（`ResourceNotFound`）或格式错误（`FormatException`）时使用。迁移可以分步进行，已有的 `throw new NotFoundException("...")` 仍能显示英文字面量。

**不要**将本地化的 `ProblemDetails` 响应文本写入日志。处理器记录英文 `Exception.Message` 和类型名。

## 验证器：注入本地化器，延迟解析消息

```csharp
public sealed class XCommandValidator : AbstractValidator<XCommand>
{
    public XCommandValidator(IStringLocalizer<SharedResources> localizer)
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage(_ => localizer["Validation.NameRequired"]);
    }
}
```

始终使用 `.WithMessage(_ => localizer["Key"])` 的 lambda 形式，将解析延至 `Validate()`，届时已设置请求区域性。不要写成 `.WithMessage(localizer["Key"])`。**资源选择**：通用验证注入 `IStringLocalizer<SharedResources>`，复用 Core 的 `Validation.*`；模块专属验证则注入 `IStringLocalizer<<Module>Resources>`，消息放在模块资源中。DI 会自动提供本地化器（`AddValidatorsFromAssembly`、`AddHeroLocalization` 和模块自身的 `AddLocalization`）。嵌套验证器（`Include(new PagedQueryValidator<T>(localizer))`）从父验证器获取它。

## 已知的预期行为

- **切换语言后，`locale` 声明要等下次签发令牌才会更新。** 提供程序读取 JWT 的 `locale` 声明。前端保存用户选择后会重新签发令牌。在此期间，应用外壳可能已经显示新语言，而 API 错误仍是旧语言。这样可避免每次已认证请求都访问数据库。
- **模拟登录时使用操作员的语言。** `StartImpersonationCommandHandler` 会移除目标用户的 `locale` 声明。跨应用移交 URL 携带 `locale`，因为租户端与管理端通常不同源，无法读取管理端的 `fsh.admin.lng`。模拟登录期间，语言切换只影响客户端，不得通过 PUT 修改被模拟用户的个人资料。
- **SignalR 不携带应用语言。** Hub 客户端自行构造请求，绕过 `apiFetch`，因此协商请求的 `Accept-Language` 取自浏览器。所有会话均如此。`handoff-locale.spec.ts` 显式列出此例外，以便其他通道遗漏语言信息时测试会失败。

## 修改资源目录时必须运行的测试

- **资源一致性。** 所有新键都须加入中性英文资源。`pt-BR` 译文可选，缺少时运行期间回退到英语，构建也能通过。仅当 `pt-BR` 中有英文资源没有的孤立键（通常来自重命名或删除），或 `pt-BR` 的 `{n}` 占位符与英文不同，构建才会失败。此规则适用于 Core 和每份 `<Module>Resources`。各模块的测试项目包含资源测试，`CatalogParityTests`（`Architecture.Tests`）还会统一枚举模块资源，因此**新增**模块资源自动得到覆盖。
- **代码到 resx 的检查。** `LocalizedKeyReferenceTests`（`Architecture.Tests`）扫描 `src/BuildingBlocks` 和 `src/Modules` 中传给 `.Localized<T>(…)`、`.Localized(…)`、包装类的 `MessageKey = "…"` 以及 `localizer["…"]` 的字面量键。目标中性资源缺键，或条目的 `{n}` 占位符需要的参数多于调用处提供的参数时，检查会失败。这样可发现拼写错误或资源选错，否则运行时可能静默回退到英文或显示原始键。测试通过文件中的声明推断本地化器类型：对于以 `…localizer` / `…Localizer` 结尾的名称，检查其 `IStringLocalizer<T>` 声明，类型未知也会失败。其他名称的本地化器字段不会扫描。只检查字面量键；若 `.Localized(...)` 使用变量键，必须在 `NonLiteralKeySites` 列出该调用点。带变量键的索引器（`localizer[titleKey]`）则完全跳过，应尽量少用，并编写专门测试。
- 测试验证器或处理器时，通过 `SharedResourcesLocalizerFactory.Create()`（测试项目 `Support/` 内的辅助类）从内嵌资源创建真实本地化器。

## 电子邮件与后台处理器

集成事件处理器运行时没有 HTTP 请求，也就没有协商出的区域性。若要翻译外发邮件，需要把收件人已保存的区域设置传给处理器。**目前尚未实现**，将由后续 PR 跟进，邮件正文暂时使用英语。
