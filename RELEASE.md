# NegativeEncoder 发布指南

一次发布使用同一个 Git 提交，交付四个自包含 .NET 运行时的安装包。下表中 `$version` 是项目版本号，例如 `6.0.0-beta.2`。表内路径相对于仓库根目录。

| 平台 | 构建入口 | 上传到 GitHub 的文件 |
| --- | --- | --- |
| Windows x64 | [package-windows.ps1](scripts/package-windows.ps1) | `artifacts/win-x64/NegativeEncoder-$version-win-x64-setup.exe` |
| Linux x86_64 | [package-linux.sh](scripts/package-linux.sh) | `artifacts/linux-x64/NegativeEncoder-$version-x86_64.AppImage` |
| Linux aarch64 | [package-linux.sh](scripts/package-linux.sh) | `artifacts/linux-arm64/NegativeEncoder-$version-aarch64.AppImage` |
| macOS Apple 芯片 | [package-macos.sh](scripts/package-macos.sh) 和 [staple-macos.sh](scripts/staple-macos.sh) | `artifacts/osx-arm64/NegativeEncoder-$version-osx-arm64.dmg` |

## 1. 确定发布提交和版本

本体从 [Latest Release](https://github.com/zyzsdy/NegativeEncoder/releases/latest) 的 HTTP 302 响应读取正式版标签，预发布版保持 `--latest=false`。
首次发布使用静态清单的客户端前，确认 [工具版本清单](TOOL-LIBRARY.md#工具版本清单) 已由 Actions 发布到 `updates` 分支，并能访问 [tools.json](https://raw.githubusercontent.com/zyzsdy/NegativeEncoder/updates/tools.json)。

先在 [桌面项目](NegativeEncoder.Desktop/NegativeEncoder.Desktop.csproj) 的 `<Version>` 中设置目标版本，并确认版本提交和要发布的修复都已进入远端发布分支。各构建机使用同一个提交和符合 [global.json](global.json) 的 .NET 10 SDK。并行打包时使用独立的源码目录，避免不同目标同时写入 `obj/`。

下面以 `next` 分支发布 beta 版为例。发布端命令在 macOS 的同一个 Bash 会话中，从仓库根目录执行，需要 Git、GitHub CLI、`jq` 和 `shasum`。把 `previous` 改为上一次发布的标签。如果 SDK 安装在 `~/.dotnet`，先将该目录加入 `PATH`。

```bash
set -euo pipefail
repo=zyzsdy/NegativeEncoder
branch=next
previous=v6.0.0-beta.1
project=NegativeEncoder.Desktop/NegativeEncoder.Desktop.csproj
git fetch --tags origin "$branch"
commit=$(git rev-parse HEAD)
test "$commit" = "$(git rev-parse FETCH_HEAD)"
test -z "$(git status --porcelain)"
git merge-base --is-ancestor "$previous" "$commit"
version=$(dotnet msbuild "$project" -nologo -p:Configuration=Release -getProperty:Version)
tag="v$version"
printf '上次标签 %s，本次标签 %s，发布提交 %s\n' "$previous" "$tag" "$commit"
gh auth status
gh run list -R "$repo" --commit "$commit"
```

核对输出的版本与目标一致，并查看该提交的跨平台 CI 结果。将草稿公开时，GitHub 会为指定的提交创建新标签。如果同名 Release 已存在，先确认其标签、目标提交和附件，再决定是否续传草稿。

## 2. 构建 Windows 和 Linux 安装包

**Windows x64。** 安装 PowerShell 7、NSIS 3 和 .NET SDK，在项目根目录运行以下命令。脚本也支持从 macOS 交叉打包，可用 `-MakeNsis` 指定编译器路径。

```powershell
pwsh -NoProfile -File scripts/package-windows.ps1
```

脚本先生成单文件 `win-x64` 程序，再用 [NSIS 定义](scripts/windows/NegativeEncoder.nsi) 生成安装器并打印 SHA-256。验证架构时，用 7-Zip 解出 `NEbin/NegativeEncoder.exe`，对这个程序运行 `file`，应显示 `PE32+` 和 `x86-64`。安装器外壳可以显示为 32 位。

<details>
<summary>macOS 构建机只有 dotnet 和 makensis 时</summary>

beta.2 的 Windows 安装器使用以下等价命令生成。后续版本若调整打包参数，以仓库的 PowerShell 脚本为准。以下命令复用第 1 节的 Bash 变量，在临时目录生成安装器，成功后再移入产物目录。

```bash
stage=$(mktemp -d)
properties=$(dotnet msbuild "$project" -nologo -target:GetAssemblyVersion '-getProperty:Version,FileVersion')
file_version=$(jq -er '.Properties.FileVersion' <<< "$properties")
dotnet publish "$project" -c Release -r win-x64 --self-contained true -o "$stage/publish" \
  -p:Product=NegativeEncoder -p:AssemblyTitle=NegativeEncoder -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none
test "$(ls -A "$stage/publish")" = NegativeEncoder.Desktop.exe
installer="NegativeEncoder-$version-win-x64-setup.exe"
makensis -INPUTCHARSET UTF8 "-DPRODUCT_VERSION=$version" "-DFILE_VERSION=$file_version" \
  "-DAPP_FILE=$stage/publish/NegativeEncoder.Desktop.exe" "-DOUTPUT_FILE=$stage/$installer" \
  scripts/windows/NegativeEncoder.nsi
mkdir -p artifacts/win-x64
mv "$stage/$installer" artifacts/win-x64/
```

</details>

**Linux x86_64 和 aarch64。** 在 Linux 主机或容器中安装 .NET SDK、`appimagetool`、`file` 和 `desktop-file-utils`。让 `appimagetool` 位于 `PATH` 中，并确保它可以取得目标架构对应的 Type 2 runtime。在同一份源码目录中可依次运行这两条命令。

```bash
scripts/package-linux.sh linux-x64
scripts/package-linux.sh linux-arm64
```

beta.2 的两个 AppImage 均在 ARM64 Linux 容器中生成。复用这种方式时，可从上游下载宿主架构的 `appimagetool-aarch64.AppImage` 和目标架构的 `runtime-x86_64`、`runtime-aarch64`，核对上游资产的 SHA-256。容器没有 FUSE 时，可先执行 `./appimagetool-aarch64.AppImage --appimage-extract`，再在 `PATH` 中放置名为 `appimagetool` 的可执行包装脚本，如下所示。将 `/tools` 换成实际解包和存放 runtime 的目录，仓库打包脚本会传入 `ARCH`。[appimagetool 下载](https://github.com/AppImage/appimagetool/releases) · [Type 2 runtime 下载](https://github.com/AppImage/type2-runtime/releases)

```sh
#!/bin/sh
set -eu
exec /tools/squashfs-root/AppRun --runtime-file "/tools/runtime-$ARCH" "$@"
```

可在对应架构的 Linux 主机上，从空目录执行成品的绝对路径并加上 `--appimage-extract`，再用 `file -L squashfs-root/AppRun` 核对主程序架构。交叉打包时也可用 `unsquashfs -offset "$(stat -c%s "$runtime")" -d "$dest" "$image"` 解包，其中 `runtime` 是生成该镜像所用的 runtime 文件，`dest` 是新目录，`image` 是成品。两个平台的主程序应分别显示 `x86-64` 和 `ARM aarch64`。

## 3. 签名、公证并装订 macOS DMG

在 Mac 上准备带私钥的 **Developer ID Application** 证书，以及可以运行 `xcrun notarytool` 和 `xcrun stapler` 的 Xcode 工具。用第一条命令查找签名身份，再将下方两处占位值换成本机证书的 SHA-1 和钥匙串配置名。首次配置时运行 `xcrun notarytool store-credentials "$NOTARY_KEYCHAIN_PROFILE"`，按提示保存凭据。

```bash
security find-identity -v -p codesigning
export MACOS_SIGN_IDENTITY='填入 Developer ID Application 证书的 SHA-1'
export NOTARY_KEYCHAIN_PROFILE='填入 notarytool 钥匙串配置名'
scripts/package-macos.sh osx-arm64
```

脚本按依赖顺序签名原生库和应用，启用 Hardened Runtime、添加时间戳，然后创建、签名并提交 DMG。记下输出的 `Submitting` 路径和提交 ID。每次提交都有独立的 `notary-*` 目录，内含原始 DMG、`submission.plist` 和 `image.sha256`。终端中断后也可凭这三项继续处理同一次提交。

```bash
submitted='填入 Submitting 输出的完整 DMG 路径'
id=$(plutil -extract id raw "$(dirname "$submitted")/submission.plist")
xcrun notarytool wait "$id" --keychain-profile "$NOTARY_KEYCHAIN_PROFILE"
scripts/staple-macos.sh "$submitted"

dmg="artifacts/osx-arm64/NegativeEncoder-$version-osx-arm64.dmg"
xcrun stapler validate "$dmg"
spctl --assess --type open --context context:primary-signature -vv "$dmg"
```

装订脚本会确认状态为 `Accepted`，核对原始 DMG 的 SHA-256，在副本上装订票据并验证签名。GitHub 附件取自输出的 `Notarized DMG` 路径，Gatekeeper 应显示 `accepted` 和 `source=Notarized Developer ID`。仍在处理时可继续运行 `wait`。若 Apple 拒绝提交，用 `xcrun notarytool log "$id" --keychain-profile "$NOTARY_KEYCHAIN_PROFILE"` 获取具体原因。

## 4. 准备发布说明并上传草稿

将四个成品汇集到发布机上表所列的路径。根据两个版本间的实际差异撰写简短中文说明，优先写用户能感知的新功能、行为变化和平台修复，附上安装方式和完整对比链接。可参考 [beta.2 发布说明](https://github.com/zyzsdy/NegativeEncoder/releases/tag/v6.0.0-beta.2)。

```bash
git log --oneline "$previous..$commit"
git diff --stat "$previous" "$commit"
release_dir=$(mktemp -d)
notes="$release_dir/notes.md"
printf '完整对比链接：https://github.com/%s/compare/%s...%s\n' "$repo" "$previous" "$tag"
${EDITOR:-vi} "$notes"
test -s "$notes"

base="NegativeEncoder-$version"
assets=(
  "artifacts/win-x64/$base-win-x64-setup.exe"
  "artifacts/linux-x64/$base-x86_64.AppImage"
  "artifacts/linux-arm64/$base-aarch64.AppImage"
  "artifacts/osx-arm64/$base-osx-arm64.dmg"
)
for path in "${assets[@]}"; do test -s "$path"; done

gh release create "$tag" -R "$repo" --draft --prerelease --target "$commit" \
  --title "NegativeEncoder $tag" --notes-file "$notes" "${assets[@]}"
```

上传中断时，用 `gh release view "$tag" -R "$repo" --json isDraft,targetCommitish,assets` 查看草稿，确认目标提交后，用 `gh release upload "$tag" -R "$repo" <缺少的文件路径>` 续传。发布正式版时，创建草稿的命令去掉 `--prerelease`，公开时按该版本的发布计划设置 Latest。

## 5. 核对附件并公开

用 GitHub 返回的 SHA-256 与最终本地文件逐项对比。这会同时检查文件名、附件数量和上传状态。macOS 使用装订后的 DMG 计算摘要。

```bash
check_assets() {
  for path in "${assets[@]}"; do
    (cd "$(dirname "$path")" && shasum -a 256 "$(basename "$path")")
  done | LC_ALL=C sort > "$release_dir/local.sha256"
  gh release view "$tag" -R "$repo" --json assets |
    jq -er '.assets[] | if .state == "uploaded" and (.digest | startswith("sha256:"))
      then (.digest[7:] + "  " + .name) else error("附件尚未上传完成或缺少 SHA-256") end' |
    LC_ALL=C sort > "$release_dir/github.sha256"
  diff -u "$release_dir/local.sha256" "$release_dir/github.sha256"
}
gh release view "$tag" -R "$repo" --json isDraft,isPrerelease,targetCommitish,body
check_assets
```

确认草稿的目标 SHA、预发布标记和简介正确，且摘要比对通过，再公开 beta 版并验证远端标签。

```bash
gh release edit "$tag" -R "$repo" --draft=false --prerelease --latest=false
git fetch origin "refs/tags/$tag:refs/tags/$tag"
test "$(git rev-parse "$tag^{commit}")" = "$commit"
check_assets
gh release view "$tag" -R "$repo" --json url,isDraft,isPrerelease
```

公开的 beta 版应显示 `isDraft: false` 和 `isPrerelease: true`。最后一条命令返回的 `url` 即用户下载四个平台安装包的入口。
