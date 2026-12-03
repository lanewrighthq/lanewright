-- The timer lane and the service lane each take their due jobs through an index of their own (P17), so that a
-- backlog of one never has to be scanned past by the other. The old index goes last: the builds hold only a SHARE
-- lock, which lets the other nodes keep reading the job table, and the exclusive lock of the drop comes at the end.
CREATE INDEX job_due_service ON job (due_at) WHERE kind = 'Service';
CREATE INDEX job_due_timer ON job (due_at) WHERE kind <> 'Service';
DROP INDEX job_due;
