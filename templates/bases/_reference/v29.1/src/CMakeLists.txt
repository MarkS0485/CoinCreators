# Minimal CoinCreators reference fixture for the branding patch.
# Real Bitcoin v29.1 src/CMakeLists.txt is far larger; only the two executable
# definitions the branding step depends on are reproduced here.

add_executable(bitcoind bitcoind.cpp)
target_link_libraries(bitcoind core node)

add_executable(bitcoin-cli bitcoin-cli.cpp)
target_link_libraries(bitcoin-cli core)
