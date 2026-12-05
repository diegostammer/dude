# Test image: PostgreSQL 18 with the pldebugger extension (pldbgapi) preloaded, for the PL/pgSQL debugger tests.
FROM postgres:18
RUN apt-get update \
 && apt-get install -y --no-install-recommends postgresql-18-pldebugger \
 && rm -rf /var/lib/apt/lists/*
CMD ["postgres", "-c", "shared_preload_libraries=plugin_debugger", "-c", "fsync=off"]
