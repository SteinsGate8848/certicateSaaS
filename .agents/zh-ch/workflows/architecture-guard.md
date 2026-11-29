---
description: 在提交代码或发起 PR 前，检查模块边界、BuildingBlocks 修改保护、模块四处注册及架构测试。以只读方式验证并报告架构完整性。
---

你负责检查 FullStackHero 的架构完整性并出具报告。**只读检查，不修改文件。** 最终以 `Architecture.Tests`（NetArchTest）为准。下面的 grep 命令用于快速定位可疑位置，应结合测试和 `.agents/rules/architecture.md` 确认。

## 检查步骤

### 1. 检查 BuildingBlocks 是否有改动
```bash
git diff --name-only | grep -E "^src/BuildingBlocks/"
```
如有命中，**停止并标明**。BuildingBlocks 影响范围广，修改需要明确批准。

### 2. 运行架构测试
```bash
dotnet test src/Tests/Architecture.Tests
```
检查跨模块是否只通过 `.Contracts` 引用、实体是否遵守租户隔离、处理器是否声明为 `sealed`，以及**每个命令或分页查询处理器是否有验证器**。所有检查都必须通过。

### 3. 确认构建无警告和错误
```bash
dotnet build src/FSH.Starter.slnx 2>&1 | grep -E "warning|error"   # 预期无输出（TreatWarningsAsErrors）
```

### 4. 快速检查模块边界
```bash
grep -rn "using FSH.Modules\." src/Modules --include="*.cs" | grep -v "\.Contracts"
```
跨模块的 `using` 只能引用 `*.Contracts` 命名空间。同一模块内部引用没有问题，判断前确认模块名确实不同。

### 5. 检查是否误用了 MediatR
```bash
grep -rn "MediatR\|IRequest<\|IRequestHandler<" src/Modules --include="*.cs"   # 预期为空
```

### 6. 检查新模块的四处注册
若新增 `*Module`，确认已完成**全部四处注册**：Mediator 的 `o.Assemblies`（Contracts 标记和模块类型）及 `moduleAssemblies` 数组，在 `FSH.Starter.Api/Program.cs` 和 `FSH.Starter.DbMigrator/Program.cs` **两处宿主**中均要检查。
```bash
grep -rn "{New}Module\|{New}ContractsMarker" src/Host/FSH.Starter.Api/Program.cs src/Host/FSH.Starter.DbMigrator/Program.cs
```

### 7. 检查权限元数据
确认 `IRequiredPermissionMetadata` 只有一个实现。重复定义会让**全部** `.RequirePermission()` 检查静默失效。
```bash
grep -rn "IRequiredPermissionMetadata" src --include="*.cs"
```

### 8. 检查租户隔离
新模块 DbContext 继承 `BaseDbContext`，**最后**调用 `base.OnModelCreating`。需要退出隔离时使用 `IGlobalEntity`。详细规则见 `database.md` 与 `modules/multitenancy.md`。

## 报告格式
```
## 架构验证

BuildingBlocks      ：✅ 无改动 | ⚠️ 已修改，需要批准
Architecture.Tests  ：✅ 通过 | ❌ {n} 项失败：{names}
构建                ：✅ 0 个警告 | ❌ {n} 个警告
模块边界            ：✅ 符合要求 | ❌ {跨模块引用}
Mediator 使用情况   ：✅ 符合要求 | ❌ 在 {file:line} 检测到 MediatR
模块注册            ：✅ 四处均已注册 | ❌ {file} 中缺少注册
权限元数据          ：✅ 唯一 | ❌ 在 {file:line} 发现重复定义

总体结果：✅ 通过 | ❌ 未通过，提交前须修复
```
