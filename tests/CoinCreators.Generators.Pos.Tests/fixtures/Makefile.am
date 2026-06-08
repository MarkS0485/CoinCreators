# Minimal real subset of PIVX v5.6.1 src/Makefile.am — only the program-name lines the
# PivxPosGenerator rebrands. Copyright (c) 2015-2022 The PIVX Core developers — MIT.

bin_PROGRAMS =
noinst_PROGRAMS =

if BUILD_BITCOIND
  bin_PROGRAMS += pivxd
endif

if BUILD_BITCOIN_UTILS
  bin_PROGRAMS += pivx-cli pivx-tx
endif

if ENABLE_WALLET
  bin_PROGRAMS += pivx-wallet
endif

# pivxd binary #
pivxd_SOURCES = pivxd.cpp
pivxd_CPPFLAGS = $(AM_CPPFLAGS) $(BITCOIN_INCLUDES)
pivxd_CXXFLAGS = $(AM_CXXFLAGS) $(PIE_FLAGS)
pivxd_LDFLAGS = $(RELDFLAGS) $(AM_LDFLAGS) $(LIBTOOL_APP_LDFLAGS)
pivxd_LIBTOOLFLAGS = $(AM_LIBTOOLFLAGS)

if TARGET_WINDOWS
pivxd_SOURCES += pivxd-res.rc
endif
pivxd_LDADD = \
  $(LIBBITCOIN_SERVER)

pivxd_LDADD += $(BOOST_LIBS) $(BDB_LIBS)

# pivx-wallet binary (NOT part of the daemon/cli/tx triple — must be left untouched) #
pivx_wallet_SOURCES = pivx-wallet.cpp
pivx_wallet_LDADD = $(LIBBITCOIN_WALLET)

# pivx-cli binary #
pivx_cli_SOURCES = pivx-cli.cpp
pivx_cli_CPPFLAGS = $(AM_CPPFLAGS) $(BITCOIN_INCLUDES) $(EVENT_CFLAGS)
pivx_cli_CXXFLAGS = $(AM_CXXFLAGS) $(PIE_FLAGS)
pivx_cli_LDFLAGS = $(RELDFLAGS) $(AM_LDFLAGS) $(LIBTOOL_APP_LDFLAGS)

if TARGET_WINDOWS
pivx_cli_SOURCES += pivx-cli-res.rc
endif

pivx_cli_LDADD = \
  $(LIBBITCOIN_CLI)

pivx_cli_LDADD += $(BOOST_LIBS) $(EVENT_LIBS)

# pivx-tx binary #
pivx_tx_SOURCES = pivx-tx.cpp
pivx_tx_CPPFLAGS = $(AM_CPPFLAGS) $(BITCOIN_INCLUDES)
pivx_tx_CXXFLAGS = $(AM_CXXFLAGS) $(PIE_FLAGS)
pivx_tx_LDFLAGS = $(RELDFLAGS) $(AM_LDFLAGS) $(LIBTOOL_APP_LDFLAGS)

if TARGET_WINDOWS
pivx_tx_SOURCES += pivx-tx-res.rc
endif

pivx_tx_LDADD = \
  $(LIBUNIVALUE)

pivx_tx_LDADD += $(BOOST_LIBS) $(BLS_LIBS)
