# Test fixtures

`legacy-sqlite-backup.zip` is a real backup ZIP downloaded from the previous SQLite version of PantryGo
(commit b78d2a9) after `seed-demo`, `create-admin --username legacyadmin` (test-only password
`LegacyAdm1nPassword`, see `BackupRestoreTests`), four orders placed through the public ordering API, one
menu image and one branded QR image. Afterwards room 3 was renamed to `Reception – الاستقبال` (to test Unicode)
and the manifest checksum updated. It contains no real data.
