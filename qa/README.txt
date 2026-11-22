YRT Music v1.4.0 x64 QA source | YRT-GPT

Source-compiled fixtures are distinct from tests of the final signed app.
The files in this folder preserve the selected current test harness source.
Their presence is not a claim that they ran, passed, or used this exact app.
Actual successful evidence identifies the final app SHA-256 in Info/Verification.
Private test media, personal local paths, raw reports, profiles, cache and user
libraries are not part of the delivery.

Use disposable fixtures and an isolated --data-dir for local-file/recycle tests.
Never point destructive fixture tests at a real music folder. A fixture test of
permanent deletion establishes only the reported disposable-file behavior.
Metadata compatibility varies across players and audio containers. Test the
actual six output formats, tags, embedded cover where supported, duration and
complete audio decoding; do not infer audio quality from an extension.

Original browser-helper and YouTube-component source is preserved separately.
Independent source compilation records a build check. The runtime report records
the observed behavior and network scope of the exact reviewed x64 application.
