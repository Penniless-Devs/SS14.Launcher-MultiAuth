-- Logins that use an auth server the user picked, instead of the one the launcher uses by default.
-- This is a separate table rather than a column on Login so that older launchers sharing this database keep working.
CREATE TABLE LoginAuthServer (
    UserId TEXT PRIMARY KEY NOT NULL, -- GUID, matches Login.UserId
    Server TEXT NOT NULL
);
