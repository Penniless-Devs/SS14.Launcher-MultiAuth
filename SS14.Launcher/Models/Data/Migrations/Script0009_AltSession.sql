-- Sessions on alt auth servers that are worth keeping, because getting a new one means sending the user
-- through their browser again (e.g. Discord logins).
CREATE TABLE AltSession (
    -- Login.UserId of the launcher account this session belongs to.
    LoginUserId TEXT NOT NULL,
    -- Address of the alt auth server.
    Server TEXT NOT NULL,
    Token TEXT NOT NULL,
    -- The user ID and name the alt auth server knows this account as.
    UserId TEXT NOT NULL,
    UserName TEXT NOT NULL,

    PRIMARY KEY (LoginUserId, Server)
);
