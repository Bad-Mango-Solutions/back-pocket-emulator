// <copyright file="ProLineProfilePreparationTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Text.Json;
using System.Text.Json.Nodes;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// CI coverage for ProLine profile preparation with slot sets.
/// </summary>
[TestFixture]
public sealed class ProLineProfilePreparationTests
{
    /// <summary>
    /// A default-set slot 2 overlay is prepared even when the base slot 2 card has no transport.
    /// </summary>
    [Test]
    public void PrepareProfile_DefaultSetSlot2Overlay_RewritesEffectiveTransport()
    {
        MachineProfile profile = new MachineProfileSerializer().Deserialize(
            """
            {
              "name": "proline-slot2-overlay",
              "cpu": { "type": "65C02", "clockSpeed": 1000000 },
              "memory": {
                "regions": [
                  {
                    "name": "main-ram",
                    "type": "composite",
                    "start": "0x0000",
                    "size": "0x10000",
                    "permissions": "rwx"
                  }
                ]
              },
              "devices": {
                "slots": {
                  "enabled": true,
                  "cards": [
                    { "slot": 2, "type": "pocketwatch", "config": { "timezoneOffset": 0 } }
                  ],
                  "defaultSet": "proline",
                  "sets": {
                    "proline": {
                      "cards": [
                        {
                          "slot": 2,
                          "type": "pocketserial",
                          "config": {
                            "jumper": "modem",
                            "cable": "proline-ssc",
                            "transport": {
                              "kind": "hayes",
                              "bind": "127.0.0.1",
                              "listenPort": 6502,
                              "mode": "telnet"
                            }
                          }
                        }
                      ]
                    }
                  }
                }
              }
            }
            """);
        string tempDirectory = Path.Join(Path.GetTempPath(), "bpe-proline-prep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            ProLineAcceptanceTests.PrepareProfile(
                profile,
                new ProfilePathResolver(libraryRoot: null),
                tempDirectory,
                raw: false);

            SlotCardProfile baseCard = profile.Slots!.Cards!.Single(card => card.Slot == 2);
            SlotSetCardProfile overlay = profile.Slots.Sets!["proline"].Cards!.Single(card => card.Slot == 2);
            JsonObject overlayConfig = JsonNode.Parse(overlay.Config!.Value.GetRawText())!.AsObject();
            Assert.Multiple(() =>
            {
                Assert.That(baseCard.Config!.Value.TryGetProperty("transport", out _), Is.False);
                Assert.That(overlayConfig["transport"]!["listenPort"]!.GetValue<int>(), Is.EqualTo(0));
                Assert.That(overlayConfig["transport"]!["mode"]!.GetValue<string>(), Is.EqualTo("telnet"));
                Assert.That(overlayConfig["transport"]!["kind"]!.GetValue<string>(), Is.EqualTo("hayes"));
            });
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    /// <summary>
    /// A drive image on a non-default slot set is copied to temp and the original path is rewritten.
    /// </summary>
    [Test]
    public void PrepareProfile_NonDefaultSetDriveImage_CopiesAndRewritesPath()
    {
        string workDirectory = Path.Join(Path.GetTempPath(), "bpe-proline-prep-" + Guid.NewGuid().ToString("N"));
        string tempDirectory = Path.Join(workDirectory, "copies");
        Directory.CreateDirectory(tempDirectory);
        string originalImage = Path.Join(workDirectory, "original.do");
        File.WriteAllBytes(originalImage, [0xA9, 0x00, 0x60]);
        try
        {
            MachineProfile profile = new MachineProfileSerializer().Deserialize(
                $$"""
                {
                  "name": "proline-nondefault-image",
                  "cpu": { "type": "65C02", "clockSpeed": 1000000 },
                  "memory": {
                    "regions": [
                      {
                        "name": "main-ram",
                        "type": "composite",
                        "start": "0x0000",
                        "size": "0x10000",
                        "permissions": "rwx"
                      }
                    ]
                  },
                  "devices": {
                    "slots": {
                      "enabled": true,
                      "cards": [
                        {
                          "slot": 2,
                          "type": "pocketserial",
                          "config": {
                            "transport": {
                              "kind": "hayes",
                              "bind": "127.0.0.1",
                              "listenPort": 6502,
                              "mode": "telnet"
                            }
                          }
                        }
                      ],
                      "defaultSet": "boot",
                      "sets": {
                        "boot": {
                          "cards": [
                            { "slot": 4, "type": null }
                          ]
                        },
                        "games": {
                          "cards": [
                            { "slot": 3, "type": "" },
                            {
                              "slot": 6,
                              "type": "disk-ii-compatible",
                              "config": {
                                "drives": [
                                  { "unit": 1, "image": {{JsonSerializer.Serialize(originalImage)}} }
                                ]
                              }
                            }
                          ]
                        }
                      }
                    }
                  }
                }
                """);

            ProLineAcceptanceTests.PrepareProfile(
                profile,
                new ProfilePathResolver(libraryRoot: null),
                tempDirectory,
                raw: false);

            SlotSetCardProfile gamesCard = profile.Slots!.Sets!["games"].Cards!.Single(card => card.Slot == 6);
            string rewrittenImage = ReadDrivePath(gamesCard.Config!.Value, "image")
                ?? throw new InvalidOperationException("The prepared non-default set card is missing image.");
            Assert.Multiple(() =>
            {
                Assert.That(rewrittenImage, Does.StartWith(tempDirectory));
                Assert.That(rewrittenImage, Is.Not.EqualTo(originalImage));
                Assert.That(File.Exists(rewrittenImage), Is.True);
                Assert.That(File.ReadAllBytes(rewrittenImage), Is.EqualTo(new byte[] { 0xA9, 0x00, 0x60 }));
                Assert.That(File.Exists(originalImage), Is.True);
            });
        }
        finally
        {
            Directory.Delete(workDirectory, recursive: true);
        }
    }

    private static string? ReadDrivePath(JsonElement config, string propertyName)
    {
        if (!config.TryGetProperty("drives", out JsonElement drives) || drives.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (JsonElement drive in drives.EnumerateArray())
        {
            if (drive.ValueKind == JsonValueKind.Object
                && drive.TryGetProperty(propertyName, out JsonElement value)
                && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString();
            }
        }

        return null;
    }
}