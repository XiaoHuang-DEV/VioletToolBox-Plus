# frontend — 界面

React 页面与后端 Bridge 的调用层，构建产物交给 WPF 内嵌。

## 输入

- `src/` 暴露的 Bridge 方法名与参数，类型集中在 `src/lib/api.ts`

## 过程

1. 页面只通过 `src/lib/api.ts` 调后端，不直接拼 adb、fastboot 命令
2. 中英文案同时写在 `src/i18n/zh.ts` 和 `src/i18n/en.ts`，两边键集合保持一致
3. 破坏性操作在页面上先收集确认词，再由后端二次校验

## 产出

- `dist/`，构建后复制为安装目录的 `WebUIDist/`

## 检查

`npm run lint`、`npx tsc --noEmit`、`npm test`、`npm run check:i18n` 全过。
