# Filee 定制版维护

仓库为 TheBadRoger/Filee。默认分支设为 `ncm`，定制提交、PR 和版本标签都从这里开始。保持 `main` 与 KnifeLemon/Filee 的 main 一致，禁止把 ncm 合回 main。不要在 GitHub 的 Sync fork 中对 ncm 选择丢弃提交。

## 自动同步

1. [Settings](https://github.com/TheBadRoger/Filee/settings) 中确认默认分支是 ncm，在 [Actions](https://github.com/TheBadRoger/Filee/actions) 启用工作流。定时工作流从默认分支运行。
2. [Sync Filee upstream](https://github.com/TheBadRoger/Filee/actions/workflows/sync-upstream.yml) 每 5 分钟检查，也可选 ncm 点 Run workflow。GitHub 可能延迟调度，长期不活跃时需重新启用。先快进 main，再把上游同一提交合到 ncm，不强推、不自动发布。
3. 默认使用 GITHUB_TOKEN。若上游修改工作流导致推送被拒绝，或希望自动推送触发 CI，在 Settings → Secrets and variables → Actions 添加 UPSTREAM_SYNC_TOKEN。使用仅授权此仓库的 fine-grained PAT，授予 Contents 和 Workflows 读写权限，到期后更换。分支规则也要允许对应身份推送。默认令牌推送通常不会触发 push CI。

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
git merge --no-ff upstream/main
# 如有冲突，逐个解决，git add 这些文件后执行 git merge --continue
dotnet test tests/Filee.App.Tests --filter FullyQualifiedName~UpdateService
git push origin ncm
```

保留 fork 的更新地址、公钥和工作流。需要撤销正在进行的冲突合并可用 `git merge --abort`。若提示 main diverged，先比较 `git log --left-right origin/main...upstream/main`，查清独有提交来源。不要强推。手动同步后重新运行工作流。

## 第一次正式发布前

安装 global.json 指定的 .NET SDK、PowerShell 7 和 GitHub CLI，登录 gh 并确认目标仓库为 TheBadRoger/Filee。准备 Windows 代码签名证书。运行一次：

```powershell
pwsh build/new-update-key.ps1 -PrivateKeyPath D:\keys\filee-ncm.pem
```

把输出的公钥替换到 Directory.Build.props 的 FileeUpdatePublicKey，提交到 ncm。私钥和口令离线备份，绝不提交。上游公钥尚未替换时 Release 会停止。Windows 默认跟随当前已签名程序的发布者，也可在 FileeExpectedPublisher 和 FileeExpectedIssuer 填自己的证书主题和颁发者。以后沿用同一更新密钥，换钥前需规划旧客户端迁移。

## 每次发布

确认 ncm 已同步并通过测试，选择高于已发布版本的三段数字版本，更新 CHANGELOG.md 和 Directory.Build.props 中的 Version 并提交。以下仅为示例：

```powershell
git switch ncm
git pull --ff-only origin ncm
git push origin ncm
git tag v2.6.1
git push origin v2.6.1
# 等 Release 工作流成功生成草稿，在签名机上执行
gh repo set-default TheBadRoger/Filee
pwsh build/sign-release.ps1 -Version 2.6.1 -CertificateThumbprint YOUR_THUMBPRINT -UpdateKey D:\keys\filee-ncm.pem -NoMirror
```

确认 [最新正式版](https://github.com/TheBadRoger/Filee/releases/latest) 包含安装包、SHA256SUMS 和对应 .sig，再用旧定制版验证更新。草稿和预发布不会作为正式更新。上游客户端首次切换需手动安装定制版。引擎、字体等资源仍沿用原有来源。
