# Minimal real subset of Ravencoin v4.6.1 src/Makefile.am, carrying the exact program-name lines
# the RavencoinTokenGenerator brands. Not a working Makefile — a patch-anchor fixture only.

bin_PROGRAMS =

if BUILD_RAVEND
  bin_PROGRAMS += ravend
endif

if BUILD_RAVEN_CLI
  bin_PROGRAMS += raven-cli
endif

if BUILD_RAVEN_TX
  bin_PROGRAMS += raven-tx
endif

if ENABLE_WALLET
  bin_PROGRAMS += raven-wallet
endif

# server: shared between ravend and raven-qt

# ravend binary #
ravend_SOURCES = ravend.cpp
ravend_CPPFLAGS = $(AM_CPPFLAGS) $(RAVEN_INCLUDES)
ravend_CXXFLAGS = $(AM_CXXFLAGS) $(PIE_FLAGS)
ravend_LDFLAGS = $(RELDFLAGS) $(AM_LDFLAGS) $(LIBTOOL_APP_LDFLAGS)
ravend_LIBTOOLFLAGS = $(AM_LIBTOOLFLAGS)
ravend_LDADD = $(LIBRAVEN_SERVER)

# raven-wallet binary (NOT part of the daemon/cli/tx triple — must be left untouched) #
raven_wallet_SOURCES = raven-wallet.cpp
raven_wallet_LDADD = $(LIBRAVEN_WALLET)

# raven-cli binary #
raven_cli_SOURCES = raven-cli.cpp
raven_cli_CPPFLAGS = $(AM_CPPFLAGS) $(RAVEN_INCLUDES) $(EVENT_CFLAGS)
raven_cli_CXXFLAGS = $(AM_CXXFLAGS) $(PIE_FLAGS)
raven_cli_LDFLAGS = $(RELDFLAGS) $(AM_LDFLAGS) $(LIBTOOL_APP_LDFLAGS)
raven_cli_LDADD = $(LIBRAVEN_CLI)

# raven-tx binary #
raven_tx_SOURCES = raven-tx.cpp
raven_tx_CPPFLAGS = $(AM_CPPFLAGS) $(RAVEN_INCLUDES)
raven_tx_CXXFLAGS = $(AM_CXXFLAGS) $(PIE_FLAGS)
raven_tx_LDFLAGS = $(RELDFLAGS) $(AM_LDFLAGS) $(LIBTOOL_APP_LDFLAGS)
raven_tx_LDADD = $(LIBRAVEN_COMMON)
