# Security policy

## Supported versions

Security fixes go into the newest release. Please check that the problem still exists there before you report it.

## Report a vulnerability

Do not open a public issue for a security problem. Use
[Report a vulnerability](https://github.com/lextudio/OpenDevelop/security/advisories/new) in this repository, which only the
maintainers can read. Include:

- the OpenDevelop version, and your operating system;
- the steps to reproduce the problem, or a small project that shows it;
- what an attacker could do with it.

A problem in an add-in from [opendevelop-addins](https://github.com/lextudio/opendevelop-addins) can be reported the same way.

## Opening code you do not trust

Building a project runs code from it, and so can designing or testing it. See
[workspace trust](https://opendevelop.net/manual/workspace-trust) for what OpenDevelop holds back in a folder that you have
not trusted.
