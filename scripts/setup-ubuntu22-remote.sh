#!/bin/bash
# Ubuntu 22.04 远程连接：安装并启用 SSH（可选 xrdp 图形桌面）
# 用法：在 Ubuntu 上执行 sudo bash setup-ubuntu22-remote.sh
set -e

if [ "$(id -u)" -ne 0 ]; then
    echo "请用 sudo 运行：sudo bash $0"
    exit 1
fi

echo "== 1/4 安装 openssh-server =="
apt-get update
apt-get install -y openssh-server
systemctl enable --now ssh

echo "== 2/4 防火墙放行 SSH =="
if command -v ufw >/dev/null 2>&1; then
    ufw allow 22/tcp
fi

echo "== 3/4 安装 xrdp（图形桌面，可选） =="
if [ "$INSTALL_XRDP" != "0" ]; then
    apt-get install -y xrdp
    systemctl enable --now xrdp
    systemctl enable --now xrdp-sesman 2>/dev/null || true
    if command -v ufw >/dev/null 2>&1; then
        ufw allow 3389/tcp
    fi
fi

echo "== 4/4 本机地址 =="
ip -4 addr show | awk '/inet / {print $2}'

echo ""
echo "完成。"
echo "SSH   ：ssh 用户名@IP（默认端口 22）"
echo "远程桌面：Windows「远程桌面连接」→ IP:3389（xrdp，需要已安装桌面环境）"
echo "提示：确保 Ubuntu 账号已设置密码；不要把 22/3389 直接暴露公网，建议在局域网或 VPN 内使用。"
