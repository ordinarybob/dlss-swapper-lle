# Code-signing and timestamp roots

Snapshot generated 2026-09-06 from Microsoft's public trusted-root program
[CCADB report](https://ccadb.my.salesforce-sites.com/microsoft/IncludedCACertificateReportForMSFTCSV).
Only rows marked **Included** are eligible. Code Signing and Time Stamping EKUs
select the two separate bundles. Disabled roots and TLS-only roots are excluded.

Each downloaded certificate's SHA-256 was checked against the HTTPS report.
`microsoft-roots.csv` records the selected identities, purposes and fingerprints.
Regenerate the bundles with `linux/Refresh-TrustBundles.ps1`.

`osslsigncode` runs with `-ignore-crl` for offline and proxy-safe cryptographic
chain verification against these static bundles, so online certificate
revocation lists (CRLs) are not checked. If the bundled OpenSSL libraries
require a newer glibc than the host provides (glibc older than 2.38), the
verifier falls back to a system-installed `osslsigncode` if available on `PATH`.

These bundles are a point-in-time snapshot generated on 2026-09-06 and should be
regenerated periodically with `linux/Refresh-TrustBundles.ps1` to pick up root
additions or removals; they do not reproduce Windows' complete WinVerifyTrust
policy.
