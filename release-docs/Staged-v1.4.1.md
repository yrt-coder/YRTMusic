# YRT Music v1.4.1 云端发布准备

发布工作流位于 `codex/v1.4.1-release-prep`。未添加正式批准文件时，Actions 执行脚本语法和触发条件检查。

## 1. 放好对应源码

将与签名成品对应的完整源码提交到 [release/v1.4.1-source](https://github.com/yrt-coder/YRTMusic/tree/release/v1.4.1-source)。这个分支以 main 为起点，需要用正式 v1.4.1 源码更新。包括 src、assets、构建和打包脚本、测试，以及与候选正式日期对应的 assets/ChangeLog.json 和 release.json。仓库是公开的，只提交准备发布的源码。清理源分支从 main 继承的 YRTMusic-v1.0.zip 和 YRTMusic-v1.1.zip 等历史包，以及 Build、outputs 和用户数据。源码 ZIP 会归档这个提交中的全部跟踪文件。

## 2. 准备两件 Windows x64 成品

| 附件 | 内容 |
| --- | --- |
| `YRTMusic-Setup-v1.4.1-x64.exe` | 用对应的 x64 运行目录制作，经指定 YRT-GPT 证书签署的正式安装包。 |
| `YRTMusic-v1.4.1-x64.zip` | 正式便携包。包含签名的 YRTMusic.exe、YRTMusic.exe.config、完整 Components、Info（含公开证书和版本历史），以及包内 SHA256SUMS.txt 列出的全部文件。保留相对路径。 |

签名试用文件夹可作为运行目录的起点。便携包只收录校验清单中的发布文件和清单本身。个人 data、.cache、浏览器资料和签名私钥留在发布包之外。包内 SHA256SUMS.txt 校验便携版的内容，Release 下载区的同名清单由 Actions 另外生成。

发布日以 GitHub 的实际 published_at 换算北京时间。由于「关于」的日期编进程序，准备正式成品前应先确定拟发布的北京时间日期，同步源码、便携版版本历史和程序内嵌日期，再构建并签署正式程序及安装包。旧试用 EXE 上的签名不能替代新的正式包签名。Actions 会在拟发布日期不再匹配，或当天北京时间最后两分钟时保留草稿。正式发布后还会核对 GitHub 返回的日期。

## 3. 把两件成品放入 Release 草稿

打开 [新建 Release 草稿](https://github.com/yrt-coder/YRTMusic/releases/new)，选择或填入标签 `v1.4.1`，将目标选为 `release/v1.4.1-source`。上传上述两个文件并选择 **Save draft**。保留草稿状态，Actions 会用批准的源码提交生成 `YRTMusic-v1.4.1-Source.zip` 和下载区的 `SHA256SUMS.txt`。

准备好后，提供草稿链接、源码提交 SHA、正式便携包中 YRTMusic.exe 的 SHA-256 和拟发布的北京时间日期。两个上传文件的 SHA-256 从草稿附件元数据核对。

## 4. 明确确认后触发

发布操作者通过 GitHub 插件在准备分支提交 `.github/release/v1.4.1.approved.json`。批准记录包含 publish、draft_id、source_commit、release_date_shanghai、application_sha256、installer_sha256 和 portable_sha256。只有提交明确改变这份文件时，发布任务才运行。

云端任务核验签名、程序架构、便携包内校验清单、安装后实际 EXE、卸载和签名程序内嵌日期。源码 ZIP 和外层 SHA256SUMS.txt 上传到同一草稿后，核对四件附件及源码提交，再发布。最后从公开下载地址重新下载四件附件并校验。发行说明会写明本次验收网络中歌曲海实时搜索仍未恢复，历史结果仍可查看。
