-- Logins that are not regular Space Station 14 accounts, e.g. Provider = 'steam'.
-- These have no token of their own, they log in to a server's alt auth server on connect.
-- This is a separate table rather than a column on Login so that older launchers sharing this database keep working.
CREATE TABLE LoginProvider (
    UserId TEXT PRIMARY KEY NOT NULL, -- GUID, matches Login.UserId
    Provider TEXT NOT NULL
);
