# Minimal real subset of Dash v23.1.3 src/Makefile.am for CoinCreators generator tests.

bin_PROGRAMS =

if BUILD_BITCOIND
  bin_PROGRAMS += dashd
endif

if BUILD_BITCOIN_NODE
  bin_PROGRAMS += dash-node
endif

if BUILD_BITCOIN_CLI
  bin_PROGRAMS += dash-cli
endif

if BUILD_BITCOIN_TX
  bin_PROGRAMS += dash-tx
endif

if ENABLE_WALLET
if BUILD_BITCOIN_WALLET
  bin_PROGRAMS += dash-wallet
endif
endif

# dashd & dash-node binaries #
bitcoin_daemon_sources = bitcoind.cpp
bitcoin_daemon_sources += dashd-res.rc
dashd_SOURCES = $(bitcoin_daemon_sources) init/bitcoind.cpp
dashd_CPPFLAGS = $(bitcoin_bin_cppflags)
dashd_CXXFLAGS = $(bitcoin_bin_cxxflags)
dashd_LDFLAGS = $(bitcoin_bin_ldflags)
dashd_LIBTOOLFLAGS = $(AM_LIBTOOLFLAGS)
dashd_LDADD = $(LIBBITCOIN_NODE) $(bitcoin_bin_ldadd)
dashd_LDADD += $(BOOST_LIBS)

# dash-node binary (NOT part of the daemon/cli/tx triple — must be left untouched) #
dash_node_SOURCES = $(bitcoin_daemon_sources) init/bitcoin-node.cpp
dash_node_CPPFLAGS = $(bitcoin_bin_cppflags)
dash_node_LDADD = $(LIBBITCOIN_NODE) $(bitcoin_bin_ldadd)

# dash-cli binary #
dash_cli_SOURCES = bitcoin-cli.cpp
dash_cli_CPPFLAGS = $(AM_CPPFLAGS) $(BITCOIN_INCLUDES) $(EVENT_CFLAGS)
dash_cli_CXXFLAGS = $(AM_CXXFLAGS) $(PIE_FLAGS)
dash_cli_LDFLAGS = $(LDFLAGS_WRAP_EXCEPTIONS) $(RELDFLAGS) $(AM_LDFLAGS)
dash_cli_SOURCES += dash-cli-res.rc
dash_cli_LDADD = \
  $(LIBBITCOIN_CLI)
dash_cli_LDADD += $(BACKTRACE_LIBS) $(EVENT_LIBS) $(GMP_LIBS)

# dash-tx binary #
dash_tx_SOURCES = bitcoin-tx.cpp
dash_tx_CPPFLAGS = $(AM_CPPFLAGS) $(BITCOIN_INCLUDES)
dash_tx_CXXFLAGS = $(AM_CXXFLAGS) $(PIE_FLAGS)
dash_tx_LDFLAGS = $(LDFLAGS_WRAP_EXCEPTIONS) $(RELDFLAGS) $(AM_LDFLAGS)
dash_tx_SOURCES += dash-tx-res.rc
dash_tx_LDADD = \
  $(LIBBITCOIN_COMMON)
dash_tx_LDADD += $(BACKTRACE_LIBS) $(GMP_LIBS)

# dash-wallet binary (NOT part of the daemon/cli/tx triple — must be left untouched) #
dash_wallet_SOURCES = bitcoin-wallet.cpp
dash_wallet_LDADD = $(LIBBITCOIN_WALLET)
