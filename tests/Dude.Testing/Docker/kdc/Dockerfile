# An MIT Kerberos KDC for the DUDE.TEST realm (GSSAPI tests): the user "dude" (password "dude-kerberos") and the
# service principal "mariadb/localhost", whose key is exported to /keytab/mariadb.keytab for the database server.
# The KDC answers on TCP port 88 only (port mappings of the tests are TCP).
FROM alpine:3.22
RUN apk add --no-cache krb5-server krb5
COPY krb5.conf /etc/krb5.conf
COPY kdc.conf /var/lib/krb5kdc/kdc.conf
RUN kdb5_util create -s -r DUDE.TEST -P dude-master \
 && kadmin.local -q "addprinc -pw dude-kerberos dude" \
 && kadmin.local -q "addprinc -randkey mariadb/localhost" \
 && mkdir -p /keytab \
 && kadmin.local -q "ktadd -k /keytab/mariadb.keytab mariadb/localhost" \
 && chmod 644 /keytab/mariadb.keytab
EXPOSE 88
CMD ["krb5kdc", "-n"]
