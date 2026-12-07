# OpenLDAP for the MySQL Enterprise LDAP sign-in tests (Alpine's maintained openldap and cyrus-sasl packages): the
# directory dc=dude,dc=test with the people dudeldap (simple bind, password "ldap-secret"), dudesasl (SCRAM-SHA-1 and
# SCRAM-SHA-256, password "sasl-secret") and dudegss (SASL GSSAPI with a ticket of the test KDC). SCRAM reads the
# clear-text userPassword through slapd's own auxprop plugin; GSSAPI uses the key of ldap/ldap.dude.test, which the
# tests copy from the KDC to /keytab/ldap.keytab before the server starts.
FROM alpine:3.22
RUN apk add --no-cache openldap openldap-back-mdb openldap-clients cyrus-sasl cyrus-sasl-scram cyrus-sasl-gssapiv2 krb5
COPY slapd.conf /etc/openldap/slapd.conf
COPY sasl2-slapd.conf /usr/lib/sasl2/slapd.conf
COPY sasl2-slapd.conf /etc/sasl2/slapd.conf
COPY people.ldif /etc/openldap/people.ldif
COPY krb5.conf /etc/krb5.conf
RUN mkdir -p /var/lib/openldap/openldap-data /run/openldap /keytab \
 && slapadd -f /etc/openldap/slapd.conf -l /etc/openldap/people.ldif
ENV KRB5_KTNAME=/keytab/ldap.keytab
EXPOSE 389
CMD ["slapd", "-d", "stats", "-f", "/etc/openldap/slapd.conf", "-h", "ldap:///"]
