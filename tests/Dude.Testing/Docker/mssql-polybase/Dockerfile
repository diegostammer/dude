# Test image: SQL Server for Linux with PolyBase (mssql-server-polybase, matching the server's version) for the data
# virtualization tests (XFER-0003). SQL_VERSION is 2022 (Ubuntu 22.04) or 2025 (Ubuntu 24.04). Built locally by the tests as
# dude-test-mssql-polybase:<SQL_VERSION>; never published. S3 over PolyBase on 2022 for Linux needs trace flag 13702 at
# startup; the server trusts the certificate authorities put in /var/opt/mssql/security/ca-certificates (the tests put
# the one of their MinIO there). 'polybase enabled' takes effect after a restart.
ARG SQL_VERSION=2022
FROM mcr.microsoft.com/mssql/server:${SQL_VERSION}-latest
ARG SQL_VERSION
USER root
RUN . /etc/os-release \
 && apt-get update \
 && apt-get install -y --no-install-recommends curl gnupg ca-certificates \
 && curl -fsSL https://packages.microsoft.com/keys/microsoft.asc | gpg --dearmor -o /usr/share/keyrings/microsoft-mssql.gpg \
 && echo "deb [arch=amd64 signed-by=/usr/share/keyrings/microsoft-mssql.gpg] https://packages.microsoft.com/ubuntu/${VERSION_ID}/mssql-server-${SQL_VERSION} ${VERSION_CODENAME} main" > /etc/apt/sources.list.d/mssql-server.list \
 && apt-get update \
 && apt-get install -y --no-install-recommends mssql-server mssql-server-polybase \
 && if [ "$SQL_VERSION" = 2022 ]; then /opt/mssql/bin/mssql-conf traceflag 13702 on; fi \
 && mkdir -p /var/opt/mssql/security/ca-certificates \
 && chown -R mssql /var/opt/mssql \
 && rm -rf /var/lib/apt/lists/*
USER mssql
