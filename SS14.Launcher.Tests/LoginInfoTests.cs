using System;
using NUnit.Framework;
using SS14.Launcher.Models.Data;

namespace SS14.Launcher.Tests;

[TestFixture]
public sealed class LoginInfoTests
{
    private static readonly Uri ServerA = new("https://a.example.com/");
    private static readonly Uri ServerB = new("https://b.example.com/");

    [Test]
    public void DefaultServerKeepsOriginalIds()
    {
        // Logins saved before auth servers could be picked must still be found.
        Assert.Multiple(() =>
        {
            Assert.That(LoginInfo.ForDiscord().UserId, Is.EqualTo(Guid.Parse("63736964-726f-0064-0000-000000000000")));
            Assert.That(LoginInfo.ForSteam(1, "x").UserId, Is.EqualTo(Guid.Parse("61657473-006d-0000-0100-000000000000")));
        });
    }

    [Test]
    public void EachAuthServerGetsItsOwnLogin()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LoginInfo.ForSteam(1, "x", ServerA).UserId, Is.Not.EqualTo(LoginInfo.ForSteam(1, "x").UserId));
            Assert.That(LoginInfo.ForSteam(1, "x", ServerA).UserId, Is.Not.EqualTo(LoginInfo.ForSteam(1, "x", ServerB).UserId));
            Assert.That(LoginInfo.ForSteam(1, "x", ServerA).UserId, Is.Not.EqualTo(LoginInfo.ForSteam(2, "x", ServerA).UserId));
            Assert.That(LoginInfo.ForSteam(1, "x", ServerA).UserId, Is.EqualTo(LoginInfo.ForSteam(1, "y", ServerA).UserId));
            Assert.That(LoginInfo.ForDiscord(ServerA).UserId, Is.Not.EqualTo(LoginInfo.ForDiscord(ServerB).UserId));
            Assert.That(LoginInfo.ForDiscord(ServerA).UserId, Is.Not.EqualTo(LoginInfo.ForSteam(1, "x", ServerA).UserId));
        });
    }

    [Test]
    public void DisplayNameSaysWhereALoginIsFrom()
    {
        Assert.Multiple(() =>
        {
            Assert.That(new LoginInfo { Username = "Urist" }.DisplayName, Is.EqualTo("Urist"));
            Assert.That(new LoginInfo { Username = "Urist", AuthServer = ServerA }.DisplayName, Is.EqualTo("Urist (a.example.com)"));
            Assert.That(LoginInfo.ForSteam(1, "Urist").DisplayName, Is.EqualTo("Urist (Steam)"));
            Assert.That(LoginInfo.ForSteam(1, "Urist", ServerA).DisplayName, Is.EqualTo("Urist (Steam, a.example.com)"));
        });
    }
}
