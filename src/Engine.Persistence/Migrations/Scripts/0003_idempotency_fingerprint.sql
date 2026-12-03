-- What a key was used for (a hash of the command and its target), so that the key used again for another request is
-- refused instead of answered as a duplicate (final review M10). Keys stored before this have none.
ALTER TABLE idempotency_key ADD COLUMN fingerprint bytea;
