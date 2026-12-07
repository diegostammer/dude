# The locally built MySQL Enterprise image (never published), with the SASL mechanisms its LDAP SASL plug-in needs
# (SCRAM and GSSAPI) and Kerberos tools. Only the image's name is referenced here; nothing of it is in the repository.
ARG BASE=dude-test-mysql-enterprise:26.10
FROM ${BASE}
USER root
RUN dnf install -y cyrus-sasl-scram cyrus-sasl-gssapi krb5-workstation && dnf clean all
