#!/usr/bin/env bash
# =============================================================================
# server-setup.sh  -  provision any Linux box as a Foundry coin-build node.
#
# Idempotent and distro-generic. Run it on a fresh box (as a sudo-capable user)
# and it installs everything the Foundry compile pipeline needs:
#
#   - HOST toolchain   -  for modern cmake bases (Bitcoin v28+/Namecoin nc29 era):
#                       cmake, gcc/g++, make, pkg-config, git, python3, and the
#                       mingw-w64 cross toolchain for Windows `depends` builds.
#   - Docker           -  used to compile OLD autotools forks (Litecoin/Monacoin/...)
#                       inside an Ubuntu 20.04 image that carries the boost-1.71 /
#                       OpenSSL-1.1 / BDB-5.3 toolchain the modern host lacks.
#   - coin-build:focal2 image  -  the autotools build container, built here from a
#                       real Dockerfile (no more `docker commit` drift).
#
# This script is the single source of truth for box provisioning. Once it is
# dialled in, drop its body into a cloud-init `runcmd:`/`#!/bin/bash` block to
# bring nodes up automatically.
#
# Usage:
#   ./server-setup.sh                 # full provision (host tools + docker + image)
#   ./server-setup.sh --no-image      # host tools + docker only (skip the container)
#   ./server-setup.sh --rebuild-image # force-rebuild coin-build:focal2
#   ./server-setup.sh --image-only    # only (re)build the docker image
#   ./server-setup.sh --user NAME     # add NAME to the docker group (default: invoking user)
#
# Safe to re-run: every step checks current state first.
# =============================================================================
set -euo pipefail

# ---- args -------------------------------------------------------------------
DO_HOST=1; DO_IMAGE=1; REBUILD_IMAGE=0
DOCKER_USER="${SUDO_USER:-${USER:-$(id -un)}}"
IMAGE_TAG="coin-build:focal2"
IMAGE_ALIAS="coin-build:focal"   # the code's default AutotoolsDockerImage name

while [ $# -gt 0 ]; do
  case "$1" in
    --no-image)      DO_IMAGE=0 ;;
    --image-only)    DO_HOST=0 ;;
    --rebuild-image) REBUILD_IMAGE=1 ;;
    --user)          shift; DOCKER_USER="${1:?--user needs a value}" ;;
    -h|--help)       grep '^#' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "unknown arg: $1" >&2; exit 2 ;;
  esac
  shift
done

log()  { printf '\033[1;36m==>\033[0m %s\n' "$*"; }
warn() { printf '\033[1;33mWARN:\033[0m %s\n' "$*" >&2; }
have() { command -v "$1" >/dev/null 2>&1; }

SUDO=""; [ "$(id -u)" -ne 0 ] && SUDO="sudo"

# ---- detect package manager -------------------------------------------------
PM=""
for c in apt-get dnf yum pacman zypper; do have "$c" && { PM="$c"; break; }; done
[ -n "$PM" ] || { echo "no supported package manager found" >&2; exit 1; }
log "package manager: $PM"

# Fresh cloud images often run unattended-upgrades on first boot, holding the dpkg
# lock. Wait for it (and the apt lists lock) to clear so this is cloud-init-safe.
apt_wait() {
  [ "$PM" = "apt-get" ] || return 0
  local i=0
  while $SUDO fuser /var/lib/dpkg/lock-frontend /var/lib/apt/lists/lock >/dev/null 2>&1; do
    [ "$i" -eq 0 ] && log "waiting for another apt/dpkg process (unattended-upgrades?) to finish..."
    i=$((i+1)); [ "$i" -gt 180 ] && { warn "apt lock still held after 6min  -  proceeding anyway"; break; }
    sleep 2
  done
}

pm_install() {
  apt_wait
  case "$PM" in
    apt-get) $SUDO env DEBIAN_FRONTEND=noninteractive apt-get install -y -qq "$@" ;;
    dnf|yum) $SUDO "$PM" install -y "$@" ;;
    pacman)  $SUDO pacman -S --needed --noconfirm "$@" ;;
    zypper)  $SUDO zypper --non-interactive install "$@" ;;
  esac
}
pm_refresh() {
  apt_wait
  case "$PM" in
    apt-get) $SUDO apt-get update -qq ;;
    dnf|yum) : ;;
    pacman)  $SUDO pacman -Sy --noconfirm ;;
    zypper)  $SUDO zypper --non-interactive refresh ;;
  esac
}

# =============================================================================
# 1) HOST toolchain  (cmake bases on the host + Windows cross via depends)
# =============================================================================
install_host_toolchain() {
  log "installing host build toolchain"
  pm_refresh
  if [ "$PM" = "apt-get" ]; then
    pm_install \
      ca-certificates curl wget git \
      build-essential g++ make pkg-config cmake \
      autoconf automake libtool bsdmainutils python3 python3-setuptools \
      zip unzip xz-utils bzip2 \
      ninja-build bison flex gperf xutils-dev \
      g++-mingw-w64-x86-64 binutils-mingw-w64-x86-64
    # ninja: some `depends` sub-packages (native_protobuf, libmultiprocess) build with cmake+Ninja.
    # bison/flex/gperf/xutils-dev: the Linux Qt GUI depends build (libxkbcommon needs yacc, xcb needs
    #   the xorg-macros from xutils-dev, fontconfig needs gperf)  -  without them `depends HOST=...linux-gnu`
    #   dies and only the Windows wallet is produced.
    # Bitcoin's depends/cmake builds require the POSIX threading variant of mingw
    # (std::thread). Switch the alternatives if both variants are installed.
    if update-alternatives --list x86_64-w64-mingw32-g++ >/dev/null 2>&1; then
      $SUDO update-alternatives --set x86_64-w64-mingw32-g++ /usr/bin/x86_64-w64-mingw32-g++-posix || true
      $SUDO update-alternatives --set x86_64-w64-mingw32-gcc /usr/bin/x86_64-w64-mingw32-gcc-posix || true
    fi
    install_imp_shim
    install_gh_cli
  else
    # Best-effort on non-Debian hosts: cmake bases build natively; autotools forks
    # still build inside the Ubuntu container, so full parity does not need host libs.
    pm_install ca-certificates curl wget git gcc gcc-c++ make cmake pkgconf \
               autoconf automake libtool python3 zip unzip xz bzip2 || \
      warn "some host packages may be named differently on $PM  -  install cmake/gcc/mingw manually if a build fails"
    warn "mingw-w64 cross toolchain not auto-installed on $PM; Windows cross-builds for cmake bases need it"
  fi
  log "host toolchain: $(cmake --version 2>/dev/null | head -1), $(gcc --version 2>/dev/null | head -1)"
}

# Python 3.12 removed the stdlib `imp` module, but automake's legacy `py-compile` (shipped inside the
# Qt `depends` sub-package xcb_proto 1.14.1) still does `import imp` during `make install`  -  without the
# shim the whole Linux Qt depends build dies "ModuleNotFoundError: No module named 'imp'" and only the
# Windows wallet (or nothing) is produced. The shim is purely additive (imp no longer ships) and maps the
# used API onto importlib. Idempotent: only writes when `import imp` currently fails.
install_imp_shim() {
  have python3 || return 0
  if python3 -c 'import imp' >/dev/null 2>&1; then
    log "python imp module present (no shim needed)"; return 0
  fi
  local stdlib
  stdlib=$(python3 -c 'import sysconfig; print(sysconfig.get_path("stdlib"))' 2>/dev/null) || return 0
  [ -n "$stdlib" ] || return 0
  log "installing imp compatibility shim to $stdlib/imp.py (Python 3.12 removed it; xcb_proto/py-compile needs it)"
  $SUDO tee "$stdlib/imp.py" >/dev/null <<'IMPSHIM'
# Compatibility shim for the stdlib `imp` module removed in Python 3.12 (automake py-compile / xcb_proto).
import importlib, importlib.machinery, importlib.util, os, sys, types
PY_SOURCE=1; PY_COMPILED=2; C_EXTENSION=3; PY_RESOURCE=4; PKG_DIRECTORY=5; C_BUILTIN=6; PY_FROZEN=7; SEARCH_ERROR=0
def get_magic(): return importlib.util.MAGIC_NUMBER
def get_tag(): return sys.implementation.cache_tag
def cache_from_source(path, debug_override=None): return importlib.util.cache_from_source(path, debug_override)
def source_from_cache(path): return importlib.util.source_from_cache(path)
def get_suffixes():
    return ([(s,'rb',C_EXTENSION) for s in importlib.machinery.EXTENSION_SUFFIXES]
            +[(s,'r',PY_SOURCE) for s in importlib.machinery.SOURCE_SUFFIXES]
            +[(s,'rb',PY_COMPILED) for s in importlib.machinery.BYTECODE_SUFFIXES])
def new_module(name): return types.ModuleType(name)
def acquire_lock(): pass
def release_lock(): pass
def lock_held(): return False
def find_module(name, path=None):
    for entry in (path or sys.path):
        pkg=os.path.join(entry,name)
        if os.path.isdir(pkg) and os.path.isfile(os.path.join(pkg,'__init__.py')): return (None,pkg,('','',PKG_DIRECTORY))
        src=os.path.join(entry,name+'.py')
        if os.path.isfile(src): return (open(src,'r'),src,('.py','r',PY_SOURCE))
    raise ImportError('No module named '+name)
def load_module(name, file, pathname, description):
    if description[2]==PKG_DIRECTORY:
        spec=importlib.util.spec_from_file_location(name,os.path.join(pathname,'__init__.py'),submodule_search_locations=[pathname])
    else:
        spec=importlib.util.spec_from_file_location(name,pathname)
    m=importlib.util.module_from_spec(spec); sys.modules[name]=m; spec.loader.exec_module(m); return m
def load_source(name, pathname, file=None):
    spec=importlib.util.spec_from_file_location(name,pathname); m=importlib.util.module_from_spec(spec)
    sys.modules[name]=m; spec.loader.exec_module(m); return m
load_dynamic=load_source
def reload(module): return importlib.reload(module)
IMPSHIM
  python3 -c 'import imp; imp.get_magic()' >/dev/null 2>&1 && log "imp shim OK" || warn "imp shim install did not take"
}

# The portal re-derives each finished coin's source and publishes it to the customer's GitHub repo via the
# `gh` CLI (auth'd by the GH_TOKEN env var). Without `gh` on PATH, GitHubProvisioner logs "gh CLI not
# installed  -  skipping repo provisioning" and NOTHING is published (the build still succeeds). gh is not in
# the default Ubuntu repos, so add the official GitHub CLI apt source. Idempotent.
install_gh_cli() {
  if have gh; then log "gh CLI present: $(gh --version | head -1)"; return 0; fi
  log "installing GitHub CLI (gh)  -  required for repo publishing on the portal box"
  $SUDO mkdir -p -m 755 /etc/apt/keyrings
  wget -qO- https://cli.github.com/packages/githubcli-archive-keyring.gpg | $SUDO tee /etc/apt/keyrings/githubcli-archive-keyring.gpg >/dev/null
  $SUDO chmod go+r /etc/apt/keyrings/githubcli-archive-keyring.gpg
  echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/githubcli-archive-keyring.gpg] https://cli.github.com/packages stable main" \
    | $SUDO tee /etc/apt/sources.list.d/github-cli.list >/dev/null
  pm_refresh
  pm_install gh && log "gh CLI: $(gh --version | head -1)" || warn "gh CLI install failed  -  repo publishing will be skipped until installed"
}

# =============================================================================
# 2) Docker engine
# =============================================================================
install_docker() {
  if have docker; then
    log "docker present: $(docker --version)"
  else
    log "installing docker engine"
    case "$PM" in
      apt-get) pm_install docker.io ;;
      *)       pm_install docker || warn "install docker manually for autotools (focal) builds" ;;
    esac
  fi
  $SUDO systemctl enable --now docker >/dev/null 2>&1 || warn "could not enable docker via systemd"
  if id -nG "$DOCKER_USER" 2>/dev/null | tr ' ' '\n' | grep -qx docker; then
    log "user '$DOCKER_USER' already in docker group"
  else
    log "adding user '$DOCKER_USER' to docker group (re-login needed for non-sudo docker)"
    $SUDO usermod -aG docker "$DOCKER_USER" || warn "could not add $DOCKER_USER to docker group"
  fi
}

# =============================================================================
# 3) coin-build:focal2   -  autotools build container (Ubuntu 20.04)
#    Carries the boost-1.71 / OpenSSL-1.1 / BDB-5.3 / mingw-9.3-posix toolchain
#    that old Bitcoin forks need and a modern host (24.04 / OpenSSL 3) cannot give.
# =============================================================================
build_autotools_image() {
  if ! have docker && ! $SUDO docker version >/dev/null 2>&1; then
    warn "docker unavailable  -  skipping $IMAGE_TAG build"; return 0
  fi
  local D="$SUDO docker"; have docker && D="docker"
  # sudo fallback if the group membership hasn't taken effect in this session yet
  $D version >/dev/null 2>&1 || D="$SUDO docker"

  if [ "$REBUILD_IMAGE" -eq 0 ] && $D image inspect "$IMAGE_TAG" >/dev/null 2>&1; then
    log "$IMAGE_TAG already present (use --rebuild-image to force)"
    $D image inspect "$IMAGE_ALIAS" >/dev/null 2>&1 || $D tag "$IMAGE_TAG" "$IMAGE_ALIAS"
    return 0
  fi

  log "building $IMAGE_TAG (Ubuntu 20.04 autotools + mingw toolchain)..."
  local ctx; ctx="$(mktemp -d)"; trap 'rm -rf "$ctx"' RETURN
  cat > "$ctx/Dockerfile" <<'DOCKERFILE'
# Foundry autotools coin-build image  -  old Bitcoin forks (boost1.71 / OpenSSL 1.1 / BDB 5.3).
FROM ubuntu:20.04
ENV DEBIAN_FRONTEND=noninteractive TZ=UTC
RUN apt-get update && apt-get install -y --no-install-recommends \
        ca-certificates curl wget git \
        build-essential g++ make cmake pkg-config \
        autoconf automake libtool bsdmainutils python3 \
        zip unzip xz-utils bzip2 \
        libboost-all-dev libevent-dev libssl-dev libfmt-dev \
        libdb++-dev libsqlite3-dev \
        libminiupnpc-dev libnatpmp-dev libzmq3-dev \
        libgmp-dev libsodium-dev libqrencode-dev libcurl4-openssl-dev \
        libb2-dev xutils-dev \
        ninja-build bison flex gperf \
        gcc-10 g++-10 \
        g++-mingw-w64-x86-64 binutils-mingw-w64-x86-64 \
    && rm -rf /var/lib/apt/lists/*
# Newer forks (e.g. Particl) need a C++20 compiler; Ubuntu 20.04's default g++-9 is too old
# ("configure: error: a compiler with support for C++20 ... is required"). Make g++-10/gcc-10 the
# default native compiler (still builds the older forks fine  -  gnu++14 default is unchanged).
RUN update-alternatives --install /usr/bin/gcc gcc /usr/bin/gcc-10 100 \
 && update-alternatives --install /usr/bin/g++ g++ /usr/bin/g++-10 100 \
 && update-alternatives --set gcc /usr/bin/gcc-10 \
 && update-alternatives --set g++ /usr/bin/g++-10
# cmake  -  modern forks' configure + the Bitcoin `depends` system build several packages (e.g. libfmt)
#         with cmake; without it the cross-build dies "env: 'cmake': No such file or directory".
# libfmt-dev  -  newer Litecoin/Bitcoin forks' native ./configure requires the {fmt} library
#         ("configure: error: libfmt missing").
# Old forks link std::thread -> require the POSIX mingw threading model.
RUN update-alternatives --set x86_64-w64-mingw32-g++ /usr/bin/x86_64-w64-mingw32-g++-posix \
 && update-alternatives --set x86_64-w64-mingw32-gcc /usr/bin/x86_64-w64-mingw32-gcc-posix
# Berkeley DB 4.8 from source for forks that REQUIRE libdb_cxx 4.8 (e.g. Komodo: "libdb_cxx headers
# missing"  -  the distro libdb++-dev is 5.3 and their configure rejects it). Classic db-4.8.30.NC build
# with the well-known atomic.h gcc fix; installed to /opt/db4.8 so it doesn't shadow the system BDB.
RUN cd /tmp && wget -q https://download.oracle.com/berkeley-db/db-4.8.30.NC.tar.gz \
 && tar -xzf db-4.8.30.NC.tar.gz \
 && sed -i 's/__atomic_compare_exchange/__atomic_compare_exchange_db/' db-4.8.30.NC/dbinc/atomic.h \
 && chmod -R u+rwx db-4.8.30.NC/dist \
 && cd db-4.8.30.NC/build_unix \
 && ../dist/configure --enable-cxx --disable-shared --with-pic --prefix=/opt/db4.8 >/dev/null \
 && make >/dev/null && make install >/dev/null \
 && cp -a /opt/db4.8/include /usr/include/db4.8 \
 && cd / && rm -rf /tmp/db-4.8.30.NC*
WORKDIR /src
DOCKERFILE
  $D build -t "$IMAGE_TAG" "$ctx"
  $D tag "$IMAGE_TAG" "$IMAGE_ALIAS"
  log "built $IMAGE_TAG (also tagged $IMAGE_ALIAS for the code default)"
}

# ---- run --------------------------------------------------------------------
[ "$DO_HOST" -eq 1 ] && { install_host_toolchain; install_docker; }
[ "$DO_HOST" -eq 0 ] && install_docker   # image-only still needs docker reachable
[ "$DO_IMAGE" -eq 1 ] && build_autotools_image

log "done. Verify:  cmake --version ; docker images | grep coin-build ; x86_64-w64-mingw32-g++ --version"
echo
echo "If this is the first docker install for '$DOCKER_USER', log out/in (or run: newgrp docker) before non-sudo docker works."
