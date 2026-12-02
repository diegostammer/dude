# A minimal OpenSSH server for tunnel tests: password and public-key logins, TCP forwarding on.
# sshd keeps the first value of an option, so Alpine's defaults are removed before DUDE's are added.
FROM alpine:3.22
RUN apk add --no-cache openssh \
 && ssh-keygen -A \
 && adduser -D -s /bin/sh tunnel \
 && echo "tunnel:tunnel-pass" | chpasswd \
 && mkdir -p /home/tunnel/.ssh && chown tunnel:tunnel /home/tunnel/.ssh && chmod 700 /home/tunnel/.ssh \
 && sed -i -E '/^\s*(AllowTcpForwarding|PermitOpen|PasswordAuthentication|PubkeyAuthentication|StrictModes|AuthorizedKeysFile)\b/d' /etc/ssh/sshd_config \
 && printf 'AllowTcpForwarding yes\nPermitOpen any\nPasswordAuthentication yes\nPubkeyAuthentication yes\nStrictModes no\nAuthorizedKeysFile /etc/ssh/authorized_keys\n' >> /etc/ssh/sshd_config
EXPOSE 22
CMD ["/usr/sbin/sshd", "-D", "-e"]
