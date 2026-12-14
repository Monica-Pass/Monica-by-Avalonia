# Android 与 Avalonia 功能对齐

更新：2026-12-14。以 `Monica`（Android `v1.0.320–v1.0.335/HEAD`）为产品参照；下表记录当前对齐状态与分波次路线图，不能替代跨设备真机验收。

## 开发原则

- 核心业务尽量相同：相同条目类型、字段语义、保密规则与数据交换能力。
- 用户完成任务的路径尽量相近：创建、搜索、查看、复制、编辑、收藏、归档、恢复与同步。
- 桌面遵循键盘、窗口和主从布局习惯；不要求把手机页面逐像素复制到桌面。
- Android 专属系统集成按平台处理（见“平台取舍”）；桌面保留托盘、全局快捷键、自动输入、多标签与浏览器配对等能力。
- 未知类型和高版本内容保留原数据，不能为了显示或编辑而静默降级。

## 当前范围与对齐进度

| 能力 | 优先级 | Avalonia 当前状态 | 继续对齐的工作 |
| --- | --- | --- | --- |
| 密码库与多 URL 规则 | P0 / P1 | 多密码、网站、应用绑定、自定义字段、附件、分类、收藏、归档、回收站、历史；支持 `PasswordUrlRules`（`monica.autofill.url_rules`）编解码与 Bitwarden 多 URI/匹配规则往返 | 补齐多 URL 逐项打开与每条 URL 匹配策略可视化编辑界面 |
| API Key 与原生 API Token | P0 / P1 | Android 标记字段、提供方网站、可选请求地址、加密保存 | 补齐 MDBX 原生 API Token 查看/编辑页面 |
| Wi-Fi | P2 | SSID、7 种加密类型、隐藏网络、二维码文本和图片导入、按需连接二维码、安全复制；保留企业认证/代理/静态 IP/MAC 原 JSON | 专用企业认证与网络参数编辑器（按需） |
| SSH 密钥与 GPG 密钥 | P1 / P2 | SSH 密码条目保存/查看、Bitwarden Type 5 读写往返；内置 OpenSSH 密钥生成器（`SshKeyGenerator`: Ed25519 / RSA 2048 & 4096 / ECDSA P-256 & P-384 + SHA256 指纹）与 OpenPGP v4 密钥生成器（`GpgKeyGenerator`: RSA 2048/4096 + ASCII Armor） | 接入生成器独立页签与 GPG 导入/验签 UI |
| 通行密钥（Passkeys） | P0 / P1 | 本机记录列表、搜索、公开详情、确认删除；加密私钥事务存储、主密码重加密、Windows WebAuthn 客户端；已对齐 `PasskeyExtensionMetadata`（PRF/credBlob/largeBlob）、`PasskeyTransferPolicy` 有损迁移拦截与 FIDO Alliance CXF（`CxfCodec`）导入导出（Issue #54 进展） | 补齐系统级/浏览器完整创建与断言桥接流程、USB FIDO2 硬件密钥管理 |
| 验证器（Authenticator） | P0 / P2 | TOTP（SHA1/SHA256/SHA512）/HOTP/Steam/mOTP/Yandex 模型与解析；不因标签含 steam/yandex 强改普通 TOTP 算法（#199）；KeePass `TimeOtp-Secret-Base32` + `TimeOtp-Algorithm`（SHA256/512）无损读取；导入优先发行方命名 | 对齐 HOTP 原地刷新不重排、Steam 令牌跨库元数据同步 UI |
| 安全笔记 | P0 / P2 | Markdown、多标签、附件、目录、草稿与本地保存 | 对齐笔记自定义字段与 Bitwarden 标签/Markdown 无损往返 UI |
| 钱包（Wallet） | P0 / P1 | 银行卡、证件、账单地址、支付账户；模型支持 `bankBranch`、独立姓名分段、`district`/`addressLine3`/家庭与工作联系方式、扩展 JSON 字段无损往返、30 天到期检测（`WalletExpiry`）、结构化卡包模板（`WalletPassTemplates`）与 IATA BCBP M1 登机牌解析（`BoardingPassParser`） | 补齐登机牌/会员卡条码预览卡片与拖拽排序 UI |
| 安全分析与生成器 | P1 | 与 Android 对齐的比例扣分公式（`SecurityScoreCalculator`）、钱包 30 天到期分析与已知 Passkey 站点检测；加密持久化生成器历史（未使用 8 + 已保留 50、状态筛选与保存到密码库） | 补齐按库筛选作用域与常用账号字段建议 |
| 导入导出与备份加密 | P0 / P1 | 完整实现 Issue #88 规范：`MONICA_ENC_V1`（默认兼容）与 `MONICA_ENC_V2`（600k + 68 字节 AAD 校验头、UTF-16 合法代理对校验、通过独立 Python/OpenJDK Unicode 向量测试）加解密与 Android 兼容 ZIP 导出（`MonicaZipExporter`）；加密 Bitwarden JSON 导出/解密；Bitwarden Authenticator CSV；FIDO CXF 导入导出；Monica JSON/CSV、KeePass、Aegis | 补齐交互式 Bitwarden JSON 不兼容条目审查弹窗、一键导出 KDBX 入口 |
| Bitwarden 同步与账号 | P0 / P1 | 已修复 Issue #89（Vaultwarden `Bitwarden-Client-Name`/`Bitwarden-Client-Version`/`device-type` 请求头）；支持 Type 2 与 Type 7 COSE Encrypt0、RSA-OAEP 组织/团队密钥解包（`BitwardenOrganizationKeyUnwrapper`）、Bitwarden Send 加密与链接解析（`BitwardenSendCrypto`）、设备登录审批与 5 词指纹校验（`BitwardenLoginApprovalCrypto`）、本地账号备注（`LocalRemark`）、单条损坏密文隔离、多 URI 与 Type 5 SSH 密钥写回 | 补齐 ML-DSA-44 v2 签名账号校验、Bitwarden Send 与登录审批桌面交互页面、主密码/KDF 在线修改与附件同步 |
| 跨库传输与数据库管理 | P0 / P1 | canonical MDBX、KeePass 工作区、Bitwarden/WebDAV/OneDrive；统一 `EntryFieldMappingRegistry`（Android PR #201 逐字段目标库降级/阻塞报告）；KeePass UUID 群组定位与 KDBX 对比合并引擎（`KdbxDatabaseCompareService`） | 接入迁移前降级确认对话框与 KDBX 双栏对比合并界面 |
| 云同步、文件夹备份与局域网同步 | P0 / P1 | WebDAV 安全目录探测与瞬时退避重试；自动化加密文件夹备份服务（`FolderBackupService` 原子写入+回读验证+保留手动备份）；Google Drive 加密备份客户端（`GoogleDriveBackupService`）；OneDrive 全库 ZIP 备份客户端（`OneDriveFullBackupService`）与 MDBX 同步；局域网同步删除审查策略（`DeviceDeletionReviewState`）与同库重复附件 SHA-256 恢复（`DuplicateAttachmentRecovery`，#208） | 在设置/同步页接入 Google Drive / 文件夹备份 UI 卡片，并在安装 Rust 工具链后同步更新 `crates/monica-lan-sync` 协议层 |
| Steam 账户工作区 | P1 / P2 | `SteamGuardService` 实现 `.maFile` 解析/导出（保留 `/`）、5 位 Steam Guard 验证码、HMAC-SHA1 交易/市场确认密钥（`conf`/`details`/`allow`/`cancel`）以及更换密钥自动清除陈旧 `revocation_code` | 补齐 Steam 登录审批、交易确认列表与已授权设备桌面视图 |
| 活动时间线（Timeline） | 已对齐下线 | 已与 Android `v1.0.329` 同步下线活动时间线界面与事件记录；保留回收站、密码历史及底层兼容表结构 | 无（已退休） |
| 语言、设置与个性化 | P1 / P2 | 中英文、主题（含 **AMOLED 纯黑** 与多款强调色预设 + 界面缩放配置）、离线开源许可证查看、防截屏关闭告警状态、双语设置全局搜索目录（`SettingsSearchCatalog`）与应用内 GitHub Releases 更新检查服务（`AppUpdateCheckerService`） | 补齐多语言资源外置（繁中/日/韩/欧语/阿拉伯语+RTL）与桌面快速引导 |

## 平台取舍

暂不移植 Android 输入法、无障碍服务、Shizuku/Root、HyperOS 兼容诊断、NFC 刷卡/NFC FIDO2、Android Autofill Framework、相机扫码与手机临时热点。
桌面通过浏览器配对、全局搜索、安全剪贴板、窗口防截屏和可选自动输入提供对应任务入口；二维码采用图片文件导入与按需展示。

## Wi-Fi 对齐依据

实现参照 Android 的 `data/model/WifiData.kt`、`WifiEntryDetails.kt`、
`utils/WifiQrPayload.kt`、`WifiQrParser.kt` 与 `ui/components/WifiDetailContent.kt`。
桌面修改常用字段只改 `ssid/security/hiddenNetwork`，保留原始 JSON 中其余设置；未修改时
保留原元数据文本。开放网络允许空密码，个人网络密码保持原始空白字符，不拆成多条密码。
企业网络和未知加密类型不会伪装为个人网络生成连接二维码。二维码默认隐藏，关闭详情或锁定
时释放图片和载荷，图片导入完成后清零读入缓冲区，复制走安全剪贴板。

对应回归测试：`WifiQrCodecTests`、`WifiWorkflowTests`、`WifiQrImageTests` 与
`WifiWorkflowUiTests`。真实 Android 扫码连网与操作系统 Wi-Fi 连接仍需设备验证。
