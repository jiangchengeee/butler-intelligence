# Clash Verge 安装包

源码仓库**不包含**安装包二进制（避免仓库永久膨胀 57MB）。

用到时会自动下载（Butler 的 `ClashVergeSetupService`，GitHub Releases → 镜像兜底，SHA256 校验），
也可以手动预下载：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/bootstrap-clashverge.ps1
```

当前固定版本：Clash Verge Rev **2.5.10**（x64-setup）

SHA256: `929DA9303B643B80CE309AB29F618E37A5562F515D1FA55EBF5B86C822504450`
