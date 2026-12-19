# AVB 测试私钥夹具（tests/fixtures/avb/）

本目录两枚 RSA 私钥仅作为单元测试夹具使用，**不随程序发布、不进 publish 目录、
不进安装包**。夹具属于测试工程 `tests/VioletToolBox.Tests`，不进入主程序发布产物；
`src/VioletToolBox.csproj` 另显式移除 `vendor/tools/pem/**/*.pem`，发布产物不含任何私钥。

## 文件

| 文件 | 位数 | SHA-256 |
|---|---|---|
| `testkey_rsa4096.pem` | RSA 4096 | `6a224754880a57ab9cbd308267cd157d94cf05a1c8cb851aec4090e045d24121` |
| `testkey_rsa2048.pem` | RSA 2048 | `f1d5765a2bdfb92fb08aee021107c7ac1a7a3f590dafd853771c85375ef0fbd7` |

## 来源

- 上游：AOSP `platform/external/avb` 测试数据目录 `test/data/`
  （https://android.googlesource.com/platform/external/avb/+/master/test/data/ ）
- 镜像获取：LineageOS 镜像 `LineageOS/android_external_avb`（分支 `lineage-22.2`），
  原始路径 `test/data/testkey_rsa4096.pem`、`test/data/testkey_rsa2048.pem`
  （https://github.com/LineageOS/android_external_avb/tree/lineage-22.2/test/data ）
- 许可证：Apache-2.0（与 AOSP `external/avb` 仓库一致）
- 未修改密钥内容；加载时由 `AvbKeyStore` 校验 PEM 装甲与位数，缺失或位数不符
  直接拒绝，不回落到空密钥。

## 用途与限制

- 仅用于本仓库 `AvbRebuilderTests` 单测中的密钥装载与位数校验夹具。
- 公开测试密钥，任何人可获取对应公钥，用它签名的镜像不具备任何信任保证，
  锁定 bootloader 必然校验失败。
- **不得**用于生产设备签名或正式固件发布；正式签名请使用受保护的自有密钥，
  并通过界面「自选签名密钥（.pem）」入口提供。
