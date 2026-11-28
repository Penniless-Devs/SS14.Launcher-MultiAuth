# SS14.Launcher-MultiAuth

<a href="https://weblate.spacestation14.com/engage/space-station-14-launcher/">
<img src="https://weblate.spacestation14.com/widget/space-station-14-launcher/main/svg-badge.svg" alt="Translation status" />
</a>

This is the launcher you should be using to connect to SS14 servers. Server browser, content downloads, account management. It's got it all!

This fork adds support for OAuth logins for servers that support it, and allows switching between multiple accounts. Currently, it allows a user to add Discord and Steam login to the launcher, and servers with patched RobustToolbox code can allow them to connect alongside vanilla clients. Servers supporting this only need to patch the engine on the server-side, as all of the changes remain compatible with the vanilla client engine. Server code for supporting OAuth can be found at https://github.com/Penniless-Devs/RobustToolbox-MultiAuth

# Development

Useful environment variables for development:
* `SS14_LAUNCHER_APPDATA_NAME=launcherTest` to change the user data directories the launcher stores its data in. This can be useful to avoid breaking your "normal" SS14 launcher data while developing something.
* `SS14_LAUNCHER_OVERRIDE_AUTH_URL=https://.../` to change the auth API URL to test against a local dev version of the API.
