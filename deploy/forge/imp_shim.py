# Compatibility shim for the stdlib `imp` module removed in Python 3.12.
# Installed as /usr/lib/python3.12/imp.py on the build host so legacy build helpers keep working —
# notably automake's old `py-compile` (shipped inside xcb_proto 1.14.1, a Qt-GUI `depends` sub-package)
# which does `import imp; imp.cache_from_source(...)` and otherwise dies with
# "ModuleNotFoundError: No module named 'imp'", failing the whole Linux Qt depends build.
# Purely additive — `imp` no longer ships, so nothing else defines it. Maps the used API onto importlib.
import importlib
import importlib.machinery
import importlib.util
import os
import sys
import types

# --- legacy module-type constants ---
PY_SOURCE = 1
PY_COMPILED = 2
C_EXTENSION = 3
PY_RESOURCE = 4
PKG_DIRECTORY = 5
C_BUILTIN = 6
PY_FROZEN = 7
SEARCH_ERROR = 0


def get_magic():
    return importlib.util.MAGIC_NUMBER


def get_tag():
    return sys.implementation.cache_tag


def cache_from_source(path, debug_override=None):
    return importlib.util.cache_from_source(path, debug_override)


def source_from_cache(path):
    return importlib.util.source_from_cache(path)


def get_suffixes():
    src = [(s, 'r', PY_SOURCE) for s in importlib.machinery.SOURCE_SUFFIXES]
    bc = [(s, 'rb', PY_COMPILED) for s in importlib.machinery.BYTECODE_SUFFIXES]
    ext = [(s, 'rb', C_EXTENSION) for s in importlib.machinery.EXTENSION_SUFFIXES]
    return ext + src + bc


def new_module(name):
    return types.ModuleType(name)


def acquire_lock():
    pass


def release_lock():
    pass


def lock_held():
    return False


def find_module(name, path=None):
    if path is None:
        path = sys.path
    for entry in path:
        pkg = os.path.join(entry, name)
        if os.path.isdir(pkg) and os.path.isfile(os.path.join(pkg, '__init__.py')):
            return (None, pkg, ('', '', PKG_DIRECTORY))
        src = os.path.join(entry, name + '.py')
        if os.path.isfile(src):
            return (open(src, 'r'), src, ('.py', 'r', PY_SOURCE))
    raise ImportError('No module named ' + name)


def load_module(name, file, pathname, description):
    _, _, type_ = description
    if type_ == PKG_DIRECTORY:
        spec = importlib.util.spec_from_file_location(
            name, os.path.join(pathname, '__init__.py'),
            submodule_search_locations=[pathname])
    else:
        spec = importlib.util.spec_from_file_location(name, pathname)
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


def load_source(name, pathname, file=None):
    spec = importlib.util.spec_from_file_location(name, pathname)
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


def load_dynamic(name, path, file=None):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


def reload(module):
    return importlib.reload(module)
