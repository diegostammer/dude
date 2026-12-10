#!/bin/bash
# Sourced by the image's entrypoint on the first start: the PAM account always, the Kerberos account when the KDC's
# keytab was copied in (without it the gssapi plugin does not load).
docker_process_sql --database=mysql <<<"CREATE USER dudepam@'%' IDENTIFIED VIA pam USING 'mariadb'; GRANT SELECT ON *.* TO dudepam@'%';"
if [ -s /keytab/mariadb.keytab ]; then
  docker_process_sql --database=mysql <<<"CREATE USER dude@'%' IDENTIFIED VIA gssapi USING 'dude@DUDE.TEST'; GRANT SELECT ON *.* TO dude@'%';"
fi
