# WebUI

- React 19 + TypeScript `~6.0.3`
- HeroUI v3 + Tailwind CSS 4 + Vite 8
- 页面在 `frontend/src/pages`，共享逻辑在 `frontend/src/lib`
- 设计令牌在 `frontend/src/index.css`，浅色与深色共用同一套语义变量
- 页面标题、卡片标题、说明文字保持三级层级；空态用 `PageEmpty`，不渲染假数据
- 设备操作只走 `frontend/src/lib/api.ts` 的 Bridge 封装，前端不直接执行 shell
- 长任务统一用 `awaitDone`、看门狗和事件缓冲，不按日志文本猜完成
- 构建产物输出到 `dist/webui`，不进入仓库
