set -uo pipefail
LOG="$HOME/setup.log"
echo "=== Norway box setup $(date -u +%FT%TZ) ===" > "$LOG"
export DEBIAN_FRONTEND=noninteractive

echo ">>> apt deps (native build + autotools + Qt5 + docker + tools)" | tee -a "$LOG"
sudo apt-get update -qq >>"$LOG" 2>&1
sudo apt-get install -y -qq \
  build-essential cmake pkgconf python3 \
  libtool autotools-dev automake bsdmainutils \
  libevent-dev libboost-all-dev libssl-dev libgmp-dev libsodium-dev libdb5.3++-dev \
  qtbase5-dev qttools5-dev qttools5-dev-tools libqrencode-dev libsqlite3-dev \
  jq ccache curl ca-certificates git docker.io >>"$LOG" 2>&1
sudo systemctl enable --now docker >>"$LOG" 2>&1 || true
sudo usermod -aG docker ubuntu || true

echo ">>> .NET 10 SDK" | tee -a "$LOG"
curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
bash /tmp/dotnet-install.sh --channel 10.0 --install-dir "$HOME/.dotnet" >>"$LOG" 2>&1
export PATH="$HOME/.dotnet:$PATH"
grep -q 'HOME/.dotnet' ~/.bashrc || echo 'export PATH=$HOME/.dotnet:$PATH' >> ~/.bashrc

echo ">>> github ssh + clone" | tee -a "$LOG"
chmod 600 ~/.ssh/github
cat > ~/.ssh/config <<EOF
Host github.com
  IdentityFile ~/.ssh/github
  StrictHostKeyChecking accept-new
EOF
chmod 600 ~/.ssh/config
git config --global user.name MarkS0485
git config --global user.email MarkS0485@users.noreply.github.com
git config --global --add safe.directory "$HOME/CoinCreators"
if [ -d "$HOME/CoinCreators/.git" ]; then
  cd "$HOME/CoinCreators" && git pull -q origin master >>"$LOG" 2>&1
else
  cd "$HOME" && git clone git@github.com:JACK-Just-Another-Crypto-Kit/CoinCreators.git >>"$LOG" 2>&1
fi

echo ">>> versions" | tee -a "$LOG"
{ echo "dotnet: $("$HOME/.dotnet/dotnet" --version 2>&1)"; echo "docker: $(sudo docker --version 2>&1)"; echo "qt5: $(pkg-config --modversion Qt5Core 2>&1)"; } | tee -a "$LOG"
echo "## SETUP_DONE" | tee -a "$LOG"
