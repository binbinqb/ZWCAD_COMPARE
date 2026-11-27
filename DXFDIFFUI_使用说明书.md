# DXFDIFFUI对比 插件使用说明书

[TOC]



## 1. 插件简介

`DXFDIFFUI` 是一个 ZWCAD `.NET` 插件，用于对比两张已打开图纸（OLD / NEW）的差异，并在 NEW 图纸中高亮变化实体，支持表格浏览和一键定位。

适用场景：

1. 图纸版本变更核对
2. 文本变更快速复核
3. 出图前人工差异检查

---

## 2. 环境要求

1. ZWCAD 2024（或兼容版本）
2. 插件文件：`DxfDiffPlugin.dll`
3. 已安装对应 ZWCAD .NET 运行环境（ZWCAD 自带）

---

## 3. 安装与加载

### 3.1 直接加载 DLL（推荐）

1. 打开 ZWCAD。
2. 命令行输入：`NETLOAD`
3. 选择并加载：`DxfDiffPlugin.dll`
4. 加载成功后即可使用命令。

### 3.2 从源码编译（可选）

在项目目录执行：

```powershell
dotnet msbuild .\DxfDiffPlugin.csproj /p:Configuration=Release
```

编译输出目录：

`bin\Release\DxfDiffPlugin.dll`

---

## 4. 快速开始（推荐流程）

1. 在 ZWCAD 中同时打开两张图纸（旧版本 + 新版本）。
2. 执行命令：`DXFDIFFUI`
3. 在界面中选择：
   - `Old Drawing` = 旧图
   - `New Drawing` = 新图
4. 点击 `Compare` 开始对比。
5. 差异结果会在 NEW 图中标红，并显示在表格中。
6. 点击 `Export` 可导出 CSV/TXT 变更记录，用 Excel 打开复核或归档。
7. 双击任意差异行，或点击 `Locate`，跳转定位到 NEW 图中对应实体。
8. 复核完成后点击 `Clear` 或执行 `DXFDIFFCLEAR` 恢复原色。

---

## 5. 命令说明

| 命令 | 作用 |
|---|---|
| `DXFDIFFUI` | 打开图形化差异浏览窗口（主命令） |
| `DXFDIFF` | 命令行快速对比（当前活动图作为 NEW） |
| `DXFDIFFEXPORT` | 命令行对比并导出 CSV/TXT 变更记录（当前活动图作为 NEW） |
| `DXFDIFFCLEAR` | 清除当前图纸高亮并恢复原始颜色 |
| `DXFDIFFVER` | 输出插件版本与当前加载 DLL 路径 |
| `CHECK` / `DXFCHECK` | 检查规则：`USER` 图层必须正好 2 个文本且内容完全一致 |

---

## 6. 界面功能说明（DXFDIFFUI）

### 6.1 顶部操作区

1. `Old Drawing`：选择旧图
2. `New Drawing`：选择新图
3. `Refresh`：刷新当前打开图纸列表
4. `Compare`：执行差异对比
5. `Export`：导出当前对比结果为 CSV/TXT 变更记录
6. `Locate`：定位到当前选中差异
7. `Clear`：恢复 NEW 图纸颜色并清空结果

### 6.2 差异表格字段

1. `#`：序号
2. `Change`：变更类型（`Added` / `Changed` / `Removed`）
3. `Type`：实体类型（如 `LINE`、`LWPOLYLINE`、`DBTEXT`、`MTEXT`）
4. `Layer`：图层名
5. `Handle`：实体句柄
6. `Summary`：差异摘要
7. `Old`：旧文本值（文本变更或删除时显示）
8. `Now`：新文本值（文本变更或新增时显示）
9. `Remark`：备注（如 `Changed text`、`Added text`、`Removed entity`）

### 6.3 导出字段

导出的 CSV/TXT 文件包含以下信息：

1. 导出时间、OLD 图纸路径、NEW 图纸路径
2. 序号、变更类型、实体是否存在于 NEW 图
3. 实体类型、图层、句柄
4. 中心点坐标、包围盒坐标
5. 旧文本、新文本、摘要、备注、签名

---

## 7. 差异识别规则

当前支持实体类型：

1. `LINE`
2. `LWPOLYLINE`
3. `DBTEXT`
4. `MTEXT`

行为说明：

1. 只对 NEW 图中“未匹配到 OLD”的实体做高亮（红色 ACI 1）。
2. 文本变化会尽量匹配 OLD 文本并展示 `Old` / `Now`。
3. 同一位置/样式的文本内容变化会显示为 `Changed text`。
4. 新增文本会显示为 `Added text`。

---

## 8. `CHECK` / `DXFCHECK` 规则说明

执行 `CHECK` 或 `DXFCHECK` 后：

1. 仅检查当前活动图。
2. 统计 `USER` 图层上的文本实体（`DBText`/`MText`）。
3. 必须满足：
   - 数量恰好为 `2`
   - 两条文本内容完全相同（严格比较）
4. 通过时命令行输出 `OK`；失败会弹出错误提示框。

---

## 9. 常见问题（FAQ）

### Q1：`DXFDIFFUI` 无结果或提示至少打开两张图？
请确认 ZWCAD 内已同时打开至少两张图纸，并正确选择 OLD / NEW。

### Q2：为什么只看到 NEW 图高亮？
这是设计行为：插件重点标记 NEW 图中的新增或变化项，方便复核新版本。

### Q3：定位不准确怎么办？

1. 先确保已执行 `Compare`。
2. 在结果表选中正确行后双击或点 `Locate`。
3. 若视图异常，可先手工执行一次 `ZOOM E` 再重试。
4. 仍异常时，执行 `DXFDIFFVER` 反馈版本信息和 DLL 路径以便排查。

### Q4：如何恢复图纸原始颜色？
执行 `DXFDIFFCLEAR`，或在 `DXFDIFFUI` 界面点击 `Clear`。

---

## 10. 使用注意事项

1. 对比前请确认 OLD / NEW 选择方向正确。
2. 插件当前未展开块参照进行深度语义比较。
3. 插件主要用于“快速复核”，不替代完整设计审查流程。
4. 建议在正式出图前，把关键差异再做人工确认。

---

## 11. 版本与技术支持建议

1. 执行 `DXFDIFFVER` 可查看当前版本与加载路径。
2. 反馈问题时建议同时提供：
   - 问题图纸样例
   - 操作步骤
   - 命令行输出信息
   - `DXFDIFFVER` 输出结果
