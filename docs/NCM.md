# Filee 定制版维护

仓库为 TheBadRoger/Filee。默认分支设为 `ncm`，定制提交、PR 和版本标签都从这里开始。保持 `main` 与 KnifeLemon/Filee 的 main 一致，禁止把 ncm 合回 main。不要在 GitHub 的 Sync fork 中对 ncm 选择丢弃提交。

## 转换网易云音乐文件

在“设置 → 转换引擎”中确认 FFmpeg 已就绪。按住 Ctrl 拖动一个或多个 `.ncm` 文件，在默认音频轮盘上选择 MP3、FLAC、M4A、WAV 或“与音频相同的格式”。最后一项会分别识别每首歌，适合混合导出 MP3 和 FLAC。混选 NCM 和普通音频时，请选择一个共同的目标格式。

普通音频的轮盘和自定义布局保持原样。若已自定义轮盘，可以在预设编辑器中选择“与音频相同的格式”，再将预设添加到音频轮盘。

原音频与目标格式相同且未指定改码率、声道或压缩时，Filee 复制音频流。封面和标签会重新封装，文件的整体哈希可能变化。将 MP3 转成 FLAC 无法恢复已经损失的音质。

Filee 在本机读取 NCM 标签、原音轨标签及内嵌的 JPEG 或 PNG 封面。默认尽量保留歌名、全部歌手、专辑、曲序、碟号、日期、歌词等。没有内嵌封面时不会联网补图。MP3、FLAC、M4A、Ogg 和 Opus 可以携带封面，WAV 和裸 AAC 等格式能保存的字段较少。源文件缺少或损坏的元数据可能无法恢复。

命令行也可使用安装包中的 CLI。以下命令将原音频批量导出，或将指定歌曲转换成 Opus。

```powershell
filee-cli convert --to same-audio "*.ncm"
filee-cli convert --to opus "歌曲.ncm"
```

## 自动同步

1. [Settings](https://github.com/TheBadRoger/Filee/settings) 中确认默认分支是 ncm，在 [Actions](https://github.com/TheBadRoger/Filee/actions) 启用工作流。定时工作流从默认分支运行。
2. [Sync Filee upstream](https://github.com/TheBadRoger/Filee/actions/workflows/sync-upstream.yml) 按北京时间 08:17 每三天检查一次（`17 0 */3 * *`）。GitHub 的日期步长从每月 1 日重新计算，跨月间隔可能短于三天。调度可能延迟，也可在 `ncm` 上手动运行。即使代码没有变化，每轮同步成功后也会检查上游正式版。
3. 同步任务先用 GitHub 的 `merge-upstream` 接口快进 `main` 并核对提交，再合入 `ncm`。自动合并始终保留 `ncm` 的 `.github/workflows`，避免重新引入上游 CI 和跨平台构建。其余冲突会停止同步。需要移植上游工作流改动时可用 `git diff origin/ncm origin/main -- .github/workflows` 查看。
4. 默认使用 `GITHUB_TOKEN`。如需指定同步身份，可配置仅授权本仓库的 `UPSTREAM_SYNC_TOKEN`。两种方式都会保留定制版工作流。

## 日常开发与冲突

新克隆可用 `git remote add upstream https://github.com/KnifeLemon/Filee.git`。日常在干净工作区执行：

```powershell
git switch ncm
git pull --ff-only origin ncm
git switch -c feature/my-change
# 修改和测试后提交，推送功能分支，PR 目标选 TheBadRoger/Filee 的 ncm
```

若同步在合并时失败，main 可能已更新。干净工作区执行：

```powershell
git switch ncm
git pull --ff-only origin ncm
git fetch --no-tags upstream main
git merge --no-ff --no-commit upstream/main
# 确认已进入合并状态后，保留定制版工作流
git add -A -- .github/workflows
git restore --source=HEAD --staged --worktree -- .github/workflows
git diff --cached --exit-code HEAD -- .github/workflows
# 解决其余冲突并用 git add 暂存，检查后提交
git merge --continue
dotnet test tests/Filee.App.Tests --filter FullyQualifiedName~UpdateService
git push origin ncm
```

保留 fork 的更新地址、公钥和工作流。需要撤销正在进行的冲突合并可用 `git merge --abort`。若提示 main diverged，先比较 `git log --left-right origin/main...upstream/main`，查清独有提交来源。不要强推。手动同步后重新运行工作流。

## 发布 Windows x64 定制版

定制版跟随 [上游最新正式版](https://github.com/KnifeLemon/Filee/releases/latest) 发布。只有上游的 `vX.Y.Z` 正式版高于 fork 已发布版本，且对应提交已经合入 `ncm`，同步任务才会调用 [Publish Filee NCM](https://github.com/TheBadRoger/Filee/blob/ncm/.github/workflows/ncm-release.yml)。普通推送、修改版本号、仅打标签、草稿和预发布都不会触发定制版正式发布。无需手动改版本号或打标签。

安装包沿用上游 Release 的版本号，源码取自本轮同步后的 `ncm`，会包含该分支已经合入的后续改动。若两次检查之间上游发布多个版本，只跟进最新正式版。需要立即检查或修复后重试时，在 Actions 中对 `ncm` 运行 [Sync Filee upstream](https://github.com/TheBadRoger/Filee/actions/workflows/sync-upstream.yml)。

日常推送、PR 和打标签都不运行 CI 测试或构建。只有同步任务检测到符合条件的上游新正式版时，才会直接打包 Windows x64 安装包和便携包。发布过程不运行测试。独立签名任务会复核两份 SHA-256，上传两个包、校验清单和 `.sig`，再发布为 [最新正式版](https://github.com/TheBadRoger/Filee/releases/latest)。标签指向实际构建的提交。

同版本或旧版本会跳过。若上传中断，先检查 Releases 中的草稿和已有标签，确认属于失败的构建后再处理，避免覆盖已发布文件。

## 更新签名

`Directory.Build.props` 的 `FileeUpdatePublicKey` 与本仓库 Actions Secret `NCM_UPDATE_KEY` 配对。私钥使用 ECDSA P-256、PKCS#8 PEM 格式，仅供签名任务使用。保留加密备份，切勿提交私钥。换钥前需要规划老客户端迁移，合并上游时保留 fork 的公钥和仓库地址。更新器会验证签名和安装包哈希。

自动发布的 Windows 程序没有 Authenticode 签名，Windows 可能显示未知发布者。上游客户端首次切换需手动安装定制版。引擎和字体仍沿用原有来源。
