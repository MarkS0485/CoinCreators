// Minimal CoinCreators reference fixture for the branding patch.
// Reproduces the exact lines from Bitcoin v29.1 src/common/args.cpp that the
// branding step targets; everything else is omitted.

#include <common/args.h>

const char * const BITCOIN_CONF_FILENAME = "bitcoin.conf";

fs::path GetDefaultDataDir()
{
    // Windows: C:\Users\Username\AppData\Roaming\Bitcoin
    // macOS: ~/Library/Application Support/Bitcoin
    // Unix-like: ~/.bitcoin
#ifdef WIN32
    // Windows
    fs::path legacy_path = GetSpecialFolderPath(CSIDL_APPDATA) / "Bitcoin";
    return GetSpecialFolderPath(CSIDL_LOCAL_APPDATA) / "Bitcoin";
#else
    fs::path pathRet;
    char* pszHome = getenv("HOME");
    if (pszHome == nullptr || strlen(pszHome) == 0)
        pathRet = fs::path("/");
    else
        pathRet = fs::path(pszHome);
#ifdef MAC_OSX
    // macOS
    return pathRet / "Library/Application Support/Bitcoin";
#else
    // Unix-like: ~/.bitcoin
    return pathRet / ".bitcoin";
#endif
#endif
}
