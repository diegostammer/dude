# An MIT Kerberos KDC for the DUDE.TEST realm (GSSAPI tests): the users "dude" and "dudegss" (password "dude-kerberos")
# and the service principals "mariadb/localhost" (MariaDB's GSSAPI), "mysql/localhost" (MySQL Enterprise's Kerberos
# plugin) and "ldap/ldap.dude.test" (the test LDAP server's SASL GSSAPI), whose keys are exported to /keytab/*.keytab.
# The KDC answers on TCP port 88 only (port mappings of the tests are TCP).
FROM alpine:3.22
RUN apk add --no-cache krb5-server krb5
COPY krb5.conf /etc/krb5.conf
COPY kdc.conf /var/lib/krb5kdc/kdc.conf
RUN kdb5_util create -s -r DUDE.TEST -P dude-master \
 && kadmin.local -q "addprinc -pw dude-kerberos dude" \
 && kadmin.local -q "addprinc -pw dude-kerberos dudegss" \
 && kadmin.local -q "addprinc -randkey mariadb/localhost" \
 && kadmin.local -q "addprinc -randkey mysql/localhost" \
 && kadmin.local -q "addprinc -randkey ldap/ldap.dude.test" \
 && mkdir -p /keytab \
 && kadmin.local -q "ktadd -k /keytab/mariadb.keytab mariadb/localhost" \
 && kadmin.local -q "ktadd -k /keytab/mysql.keytab mysql/localhost" \
 && kadmin.local -q "ktadd -k /keytab/ldap.keytab ldap/ldap.dude.test" \
 && chmod 644 /keytab/*.keytab
EXPOSE 88
CMD ["krb5kdc", "-n"]
