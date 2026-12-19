# docs — 解释这个工具怎么用、怎么改

只写设备安全边界、架构、打包和协作规则，不复述代码里已有的实现细节。

## 读者

| 读者 | 文档 |
|---|---|
| 使用者 | DEVICE-SAFETY、VISUAL-FLASH |
| 开发者 | ARCHITECTURE、MCP、UI、PROJECT_LAYOUT、PACKAGING、RELEASE-CHECKLIST、ROADMAP |
| 归档 | `_archive/` 下的历史变更记录，不作为现行文档维护 |

## 加一篇

1. 文件名用大写短横线，和现有文档一致
2. 在 `_index.md` 对应读者分组加一行：路径、读者、一句话
3. 从相关文档链过去，不留孤儿

## 检查

`python -I _tools/links.py` 通过；`docs/` 下每篇内容文档在 `_index.md` 出现且只出现一次，`CONTEXT.md` 与 `_index.md` 自身不算。
