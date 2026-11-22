# 正式发布日期

根目录的 `release.json` 记录 GitHub Release 的 `id`、标签和实际 `published_at`。将时间换算到 `Asia/Shanghai`，得到公开发布日期。程序从同一记录生成的 `assets/ChangeLog.json` 读取关于页与版本历史。README、发行说明与随包文档使用同一天。

v1.0.0 的原有标签为 `v1.0`，正式发布日期为 2026-10-31。v1.1 的原有标签为 `v1.1`，正式发布日期为 2026-11-04。修正已有发布的内容时沿用原 Release 身份和实际发布时间。编译、签名、资源上传和核验日期保留各自的真实时间。

从对应 Release 取得资产，按 `SHA256SUMS.txt` 核对。安装或解压后打开「关于」检查日期，也可从仓库运行以下命令核对嵌入日期与 GitHub 发布记录。

~~~powershell
.\tools\release\Verify-ReleaseDate.ps1 -ExePath .\Portable\YRTMusic.exe -CheckGitHub
~~~
