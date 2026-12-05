# MariaDB with the authentication plugins DUDE's tests sign in with:
# - auth_pam with pam_use_cleartext_plugin (the client sends mysql_clear_password): the account "dudepam" is checked by
#   pam_unix against the Linux user of the same name (password "pam-secret");
# - auth_gssapi (Kerberos): the account "dude" is the principal dude@DUDE.TEST of the test KDC (tests/Dude.Testing/Docker/kdc);
#   the service key is read from /keytab/mariadb.keytab, which the tests copy from the KDC before the server starts.
ARG BASE=mariadb:11
FROM ${BASE}
RUN apt-get update \
 && apt-get install -y --no-install-recommends mariadb-plugin-gssapi-server \
 && rm -rf /var/lib/apt/lists/* \
 && useradd -M -s /usr/sbin/nologin dudepam \
 && echo 'dudepam:pam-secret' | chpasswd \
 && mkdir -p /keytab \
 && printf 'auth required pam_unix.so\naccount required pam_unix.so\n' > /etc/pam.d/mariadb
COPY dude-auth.cnf /etc/mysql/conf.d/dude-auth.cnf
COPY auth-users.sh /docker-entrypoint-initdb.d/auth-users.sh
