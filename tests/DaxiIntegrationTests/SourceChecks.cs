using System.Text.Json;
#nullable enable
using GHelper.Input;
using GHelper.Peripherals.Mouse.Models.Daxi;

internal static class SourceChecks
{
    internal static void Run(string outputPath)
    {
        string legacyTemp = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + "-legacy.json");
        string bindingsTemp = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + "-bindings.json");
        string profilesTemp = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + "-profiles.json");
        string corruptProfilesTemp = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + "-corrupt.json");

        try
        {
            // 1. Legacy profile round-trip & duplicate trigger rejection
            var list = Profile.Defaults();
            list[0] = list[0] with { Trigger = "Mouse:Middle", Action = "Open URL", Target = "https://example.com" };
            Profile.Save(legacyTemp, list);
            if (!Profile.Load(legacyTemp).SequenceEqual(list))
                throw new Exception("Legacy profile round trip failed.");

            list[1] = list[1] with { Trigger = "Mouse:Middle" };
            try
            {
                Profile.Validate(list);
                throw new Exception("Duplicate trigger was accepted.");
            }
            catch (InvalidDataException)
            {
            }

            // 2. Direct 0xFFBB hardware protocol packet builders (0x00 handshake, 0x01 GetInfo, 0x02 SetButtonMask), checksum, and input report decoder
            byte[] hsPacket = DaxiHardware.BuildHandshakePacket(0x11, 0x22);
            var (exp5, exp6) = DaxiHardware.ComputeHandshakeResponse(0x11, 0x22);
            byte[] infoPacket = DaxiHardware.BuildGetInfoPacket();
            if (hsPacket.Length != 8
                || hsPacket[0] != 0xBB
                || hsPacket[1] != 0x00
                || hsPacket[2] != 0x01
                || hsPacket[3] != 0x02
                || hsPacket[4] != 0x03
                || hsPacket[5] != 0x11
                || hsPacket[6] != 0x22
                || !DaxiHardware.VerifyChecksum(hsPacket)
                || exp5 != ((0x33 ^ 0x55) & 0xFF)
                || exp6 != (((0x22 + exp5) ^ 0x11) & 0xFF)
                || infoPacket.Length != 8
                || infoPacket[0] != 0xBB
                || infoPacket[1] != 0x01
                || !DaxiHardware.VerifyChecksum(infoPacket))
            {
                throw new Exception("0xFFBB Loyal handshake / GetInfo packet builder failed.");
            }

            byte[] maskPacket = DaxiHardware.BuildSetMaskPacket(0xFFFF);
            if (maskPacket.Length != 8
                || maskPacket[0] != 0xBB
                || maskPacket[1] != 0x02
                || maskPacket[4] != 0xFC
                || maskPacket[5] != 0xFF
                || !DaxiHardware.VerifyChecksum(maskPacket))
            {
                throw new Exception("0xFFBB SetButtonMask packet or primary-click safety mask failed.");
            }

            using var hw = new DaxiHardware();
            byte[] wakePacket = [0xBB, 0x03, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00];
            wakePacket[7] = DaxiHardware.ComputeChecksum(wakePacket);
            _ = hw.DecodeReport(wakePacket, out bool woke);
            if (!woke)
                throw new Exception("0xFFBB wake packet was not recognized.");

            byte[] pressPacket = [0xBB, 0x04, 0x48, 0x00, 0x00, 0x00, 0x00, 0x00];
            pressPacket[7] = DaxiHardware.ComputeChecksum(pressPacket);
            var pressed = hw.DecodeReport(pressPacket, out _);
            if (!pressed.SequenceEqual(["Mouse:X1", "Hw:0040"]))
                throw new Exception("0xFFBB button press decoding failed.");

            if (hw.DecodeReport(pressPacket, out _).Count != 0)
                throw new Exception("0xFFBB held button repeat suppression failed.");

            byte[] wheelPacket = [0xBB, 0x04, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00];
            wheelPacket[7] = DaxiHardware.ComputeChecksum(wheelPacket);
            var wheelEvents = hw.DecodeReport(wheelPacket, out _);
            if (!wheelEvents.SequenceEqual(["Hw:0200"]))
                throw new Exception("0xFFBB side-wheel decoding failed.");

            // Verified live Daxi MX Pro 1 packets:
            // - report[3]=0x04 (0x0400) is the Extra / Show Desktop button
            // - report[4] is the main vertical scroll wheel delta (+1 / -1) and must NEVER emit a button trigger
            // - report[5] is the side thumb wheel delta (+1 / -1)
            byte[] extraPress = [0xBB, 0x04, 0x00, 0x04, 0x00, 0x00, 0x00, 0x12];
            byte[] extraRelease = [0xBB, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x16];
            byte[] mainWheelUp = [0xBB, 0x04, 0x00, 0x00, 0x01, 0x00, 0x00, 0x17];
            byte[] mainWheelDown = [0xBB, 0x04, 0x00, 0x00, 0xFF, 0x00, 0x00, 0xE9];
            byte[] sideWheelUp = [0xBB, 0x04, 0x00, 0x00, 0x00, 0x01, 0x00, 0x17];
            if (!hw.DecodeReport(extraPress, out _).SequenceEqual(["Hw:0400"])
                || hw.DecodeReport(extraRelease, out _).Count != 0
                || hw.DecodeReport(mainWheelUp, out _).Count != 0
                || hw.DecodeReport(mainWheelDown, out _).Count != 0
                || !hw.DecodeReport(sideWheelUp, out _).SequenceEqual(["Hw:0100"])
                || DaxiHardware.TriggerToHardwareBit("Hw:0400") != 0x0400)
            {
                throw new Exception("0xFFBB Extra button (0x0400) or main/side wheel isolation failed.");
            }

            // Extra must remain observable while the cursor crosses profiles, including
            // profiles that leave the button native and assignments that keep Show Desktop.
            var nativeProfile = new UserProfile("default", "Default", true, [], []);
            var extraProfile = new UserProfile("extra", "Extra app", false,
                [new Slot("Extra", Trigger: "Hw:0400", Action: "Keyboard shortcut", Target: "Escape")], []);
            var routingDoc = new ProfileDocument(1, [nativeProfile, extraProfile]);
            if (DaxiHardware.ComputeRoutingMask(routingDoc, nativeProfile, true, false) != 0x0400
                || DaxiHardware.ComputeRoutingMask(routingDoc, extraProfile, true, false) != 0x0400
                || DaxiHardware.ComputeRoutingMask(routingDoc, extraProfile, false, false) != 0
                || DaxiHardware.ComputeRoutingMask(routingDoc, extraProfile, true, true) != DaxiHardware.SafeInterceptAllMask)
                throw new Exception("Extra redirection changed across profile transitions or failed to pause.");

            extraProfile.Bindings[0] = extraProfile.Bindings[0] with { Replace = false };
            if (DaxiHardware.ComputeRoutingMask(routingDoc, extraProfile, true, false) != 0x0400)
                throw new Exception("Extra assignment with original action retained was not observable.");
            extraProfile.Bindings[0] = extraProfile.Bindings[0] with { Enabled = false };
            if (DaxiHardware.ComputeRoutingMask(routingDoc, nativeProfile, true, false) != 0)
                throw new Exception("Disabled Extra assignment redirected the native button.");
            extraProfile.Bindings[0] = extraProfile.Bindings[0] with { Enabled = true, Action = "None" };
            if (DaxiHardware.ComputeRoutingMask(routingDoc, nativeProfile, true, false) != 0)
                throw new Exception("Unassigned Extra button was redirected.");
            extraProfile.Bindings[0] = extraProfile.Bindings[0] with { Action = "Disable button" };
            if (DaxiHardware.ComputeRoutingMask(routingDoc, nativeProfile, true, false) != 0x0400)
                throw new Exception("Disable Extra did not redirect the native Show Desktop action.");

            hw.ResetHeldState();
            byte[] corruptExtra = (byte[])extraPress.Clone();
            corruptExtra[7] ^= 1;
            if (hw.DecodeReport(corruptExtra, out _).Count != 0
                || !hw.DecodeReport(extraPress, out _).SequenceEqual(["Hw:0400"])
                || hw.DecodeReport(extraPress, out _).Count != 0
                || hw.DecodeReport(extraRelease, out _).Count != 0
                || !hw.DecodeReport(extraPress, out _).SequenceEqual(["Hw:0400"]))
                throw new Exception("Extra press/release/repress or corrupt-report handling failed.");

            // 3. Automatic migration from bindings.json -> profiles.json Default profile without data loss
            List<Slot> oldBindings = [];
            oldBindings = Bindings.Upsert(oldBindings, new Slot("Back Button", "", "Mouse:X1", "Open URL", "github.com", Replace: true, Enabled: true));
            oldBindings = Bindings.Upsert(oldBindings, new Slot("Thumb Button", "", "Hw:0040", "Task View", "", Replace: false, Enabled: true));
            Bindings.Save(bindingsTemp, oldBindings);

            var migratedDoc = ProfileStore.LoadOrMigrate(profilesTemp, bindingsTemp, null);
            var defaultProf = ProfileStore.GetDefault(migratedDoc);
            if (migratedDoc.Profiles.Count != 1
                || !defaultProf.IsDefault
                || defaultProf.Name != "Default"
                || defaultProf.Bindings.Count != 2
                || defaultProf.Bindings[0].Target != "https://github.com"
                || defaultProf.Bindings[1].Replace != false
                || !File.Exists(bindingsTemp)
                || !File.Exists(profilesTemp))
            {
                throw new Exception("Automatic migration from bindings.json to Default profile failed.");
            }

            // 4. Corrupt profiles.json preservation check
            const string badJson = "{ broken json !!!";
            File.WriteAllText(corruptProfilesTemp, badJson);
            try
            {
                _ = ProfileStore.LoadOrMigrate(corruptProfilesTemp, null, null);
                throw new Exception("Corrupt profiles.json should have been rejected.");
            }
            catch (Exception)
            {
                if (File.ReadAllText(corruptProfilesTemp) != badJson)
                    throw new Exception("Corrupt profiles.json was modified instead of preserved.");
            }

            // 5. Profile CRUD, Default protection, full-path disambiguation, and conflict move/cancel
            try
            {
                _ = ProfileStore.DeleteProfile(migratedDoc, ProfileStore.DefaultId);
                throw new Exception("Deleting Default profile was allowed.");
            }
            catch (InvalidDataException) { }

            try
            {
                _ = ProfileStore.RenameProfile(migratedDoc, ProfileStore.DefaultId, "CustomDefault");
                throw new Exception("Renaming Default profile was allowed.");
            }
            catch (InvalidDataException) { }

            var (doc1, emptyProf) = ProfileStore.CreateProfile(migratedDoc, "Photoshop", copyFromProfileId: null);
            if (emptyProf.Bindings.Count != 0)
                throw new Exception("Empty profile creation was not empty.");

            var (doc2, copiedProf) = ProfileStore.CreateProfile(doc1, "Browser", copyFromProfileId: ProfileStore.DefaultId);
            if (copiedProf.Bindings.Count != 2)
                throw new Exception("Copied profile did not clone source bindings.");

            doc2 = ProfileStore.RenameProfile(doc2, copiedProf.Id, "WebBrowser");

            // Link two apps to Photoshop, plus an app with the SAME filename in a different folder to WebBrowser
            doc2 = ProfileStore.LinkApp(doc2, emptyProf.Id, @"C:\Program Files\Adobe\Photoshop.exe", moveIfLinkedElsewhere: false);
            doc2 = ProfileStore.LinkApp(doc2, emptyProf.Id, @"C:\Tools\SuiteA\helper.exe", moveIfLinkedElsewhere: false);
            doc2 = ProfileStore.LinkApp(doc2, copiedProf.Id, @"D:\OtherSuite\helper.exe", moveIfLinkedElsewhere: false);

            if (ProfileStore.ResolveForExecutable(doc2, @"c:\tools\suitea\helper.exe").Profile.Name != "Photoshop"
                || ProfileStore.ResolveForExecutable(doc2, @"d:\othersuite\helper.exe").Profile.Name != "WebBrowser"
                || !ProfileStore.ResolveForExecutable(doc2, @"C:\Windows\notepad.exe").Profile.IsDefault
                || !ProfileStore.ResolveForExecutable(doc2, null).Profile.IsDefault)
            {
                throw new Exception("Full-path app resolution or Default fallback failed.");
            }

            // Conflict check: linking Photoshop.exe to WebBrowser must report conflict with Photoshop
            var conflict = ProfileStore.CheckAppConflict(doc2, copiedProf.Id, @"C:\Program Files\Adobe\Photoshop.exe");
            if (conflict == null || conflict.ExistingProfileName != "Photoshop")
                throw new Exception("Duplicate app link conflict was not detected.");

            // Cancel path (moveIfLinkedElsewhere = false) must reject and keep link on Photoshop
            try
            {
                _ = ProfileStore.LinkApp(doc2, copiedProf.Id, @"C:\Program Files\Adobe\Photoshop.exe", moveIfLinkedElsewhere: false);
                throw new Exception("Conflicting app link was accepted without move approval.");
            }
            catch (InvalidDataException) { }

            // Move path (moveIfLinkedElsewhere = true) must move link atomically to WebBrowser
            doc2 = ProfileStore.LinkApp(doc2, copiedProf.Id, @"C:\Program Files\Adobe\Photoshop.exe", moveIfLinkedElsewhere: true);
            if (ProfileStore.ResolveForExecutable(doc2, @"C:\Program Files\Adobe\Photoshop.exe").Profile.Name != "WebBrowser"
                || doc2.Profiles.First(p => p.Id == emptyProf.Id).LinkedApps.Count != 1)
            {
                throw new Exception("Moving app link across profiles failed.");
            }

            // Delete profile check
            doc2 = ProfileStore.DeleteProfile(doc2, copiedProf.Id);
            if (!ProfileStore.ResolveForExecutable(doc2, @"C:\Program Files\Adobe\Photoshop.exe").Profile.IsDefault)
                throw new Exception("Deleted profile's app did not fall back to Default.");

            // 6. Hardware identity & shortcut checks
            if (!RawInput.IsDaxiName("Daxi MX1 BT1")
                || !RawInput.IsDaxiHardwarePath(@"\\?\HID#VID_276D&PID_1902&MI_01&Col02")
                || RawInput.IsDaxiName("HID Keyboard Device"))
            {
                throw new Exception("Device identity check failed.");
            }

            if (!ShortcutParser.Parse("Ctrl+Shift+T").SequenceEqual(new ushort[] { 0x11, 0x10, 0x54 })
                || !ShortcutParser.Parse("F5").SequenceEqual(new ushort[] { 0x74 })
                || !ShortcutParser.Parse("Delete").SequenceEqual(new ushort[] { 0x2E })
                || !ShortcutParser.Parse("Backspace").SequenceEqual(new ushort[] { 0x08 })
                || !ShortcutParser.Parse("PageUp").SequenceEqual(new ushort[] { 0x21 })
                || !ShortcutParser.Parse("PageDown").SequenceEqual(new ushort[] { 0x22 })
                || !ShortcutParser.Parse("Shift").SequenceEqual(new ushort[] { 0x10 })
                || !ShortcutParser.Parse("Ctrl").SequenceEqual(new ushort[] { 0x11 })
                || !ShortcutParser.Parse("Alt").SequenceEqual(new ushort[] { 0x12 })
                || !ShortcutParser.Parse("Win").SequenceEqual(new ushort[] { 0x5B }))
            {
                throw new Exception("Shortcut parse failed.");
            }

            if (!ShortcutParser.TryRecordKeyEvent(new System.Windows.Forms.KeyEventArgs(System.Windows.Forms.Keys.Delete), false, out string delRec) || delRec != "Delete"
                || !ShortcutParser.TryRecordKeyEvent(new System.Windows.Forms.KeyEventArgs(System.Windows.Forms.Keys.Back), false, out string backRec) || backRec != "Backspace"
                || !ShortcutParser.TryRecordKeyEvent(new System.Windows.Forms.KeyEventArgs(System.Windows.Forms.Keys.PageUp), false, out string puRec) || puRec != "PageUp"
                || !ShortcutParser.TryRecordKeyEvent(new System.Windows.Forms.KeyEventArgs(System.Windows.Forms.Keys.PageDown), false, out string pdRec) || pdRec != "PageDown"
                || !ShortcutParser.TryNormalizeModifierKey(System.Windows.Forms.Keys.ShiftKey, out string shiftMod) || shiftMod != "Shift"
                || !ShortcutParser.TryNormalizeModifierKey(System.Windows.Forms.Keys.LWin, out string winMod) || winMod != "Win")
            {
                throw new Exception("Shortcut recording helper failed for standalone keys/modifiers.");
            }

            PointerSpeedTests.RunSelfTest();
            File.WriteAllText(outputPath, "PASS: 0xFFBB hardware protocol, bindings.json->Default migration, corrupt file protection, profile CRUD, full-path .exe disambiguation, conflict move/cancel, shortcuts, and per-profile pointer speed (migration, persistence, copy, validation, switching, pause, exit, external changes and failure recovery).");
        }
        finally
        {
            foreach (string f in new[] { legacyTemp, bindingsTemp, profilesTemp, corruptProfilesTemp })
            {
                if (File.Exists(f))
                    File.Delete(f);
            }
        }
    }

}
internal static class PointerSpeedTests
{
    internal static void RunSelfTest()
    {
        static void Check(bool condition, string message)
        {
            if (!condition)
                throw new Exception("Pointer speed: " + message);
        }

        int current = 11;
        var writes = new List<int>();
        using (var controller = new PointerSpeedController(() => current, speed => { current = speed; writes.Add(speed); }))
        {
            controller.Apply(null, true);
            Check(writes.Count == 0, "Profiles without a speed must not change Windows settings.");
            controller.Apply(5, true);
            controller.Apply(5, true);
            controller.Apply(16, true);
            Check(writes.SequenceEqual(new[] { 5, 16 }), "Switching profiles must apply once per speed change.");
            controller.Apply(null, true);
            Check(current == 11, "Fallback must restore the original speed.");
            controller.Apply(1, true);
            controller.Apply(1, false);
            Check(current == 11, "Pause must restore the original speed.");
            controller.Apply(20, true);
            current = 13; // A preference changed outside Daxi must be preserved.
            controller.Restore();
            Check(current == 13, "Restore overwrote an external speed change.");
            controller.Apply(8, true);
            current = 12;
            controller.Apply(4, true);
            controller.Restore();
            Check(current == 12, "Profile switching lost the updated Windows baseline.");
            controller.Apply(7, true);
        }
        Check(current == 12, "Exit must restore the original speed.");

        var legacy = JsonSerializer.Deserialize<ProfileDocument>(
            "{\"Version\":1,\"Profiles\":[{\"Id\":\"default\",\"Name\":\"Default\",\"IsDefault\":true,\"Bindings\":[],\"LinkedApps\":[]}]}")!;
        var doc = ProfileStore.ValidateAndNormalize(legacy);
        Check(ProfileStore.GetDefault(doc).PointerSpeed == null, "Old profiles must retain the Windows speed.");
        doc = ProfileStore.UpdatePointerSpeed(doc, ProfileStore.DefaultId, 1);
        var (copiedDoc, copy) = ProfileStore.CreateProfile(doc, "Copied speed", ProfileStore.DefaultId);
        Check(copy.PointerSpeed == 1, "Copy must preserve the pointer speed.");
        var (emptyDoc, empty) = ProfileStore.CreateProfile(copiedDoc, "Empty speed", null);
        Check(empty.PointerSpeed == null, "Empty profiles must use the Windows speed.");
        doc = ProfileStore.UpdatePointerSpeed(emptyDoc, copy.Id, 20);
        doc = ProfileStore.RenameProfile(doc, copy.Id, "Renamed speed");
        doc = ProfileStore.LinkApp(doc, copy.Id, @"C:\Apps\speed.exe", false);
        doc = ProfileStore.UpdateBindings(doc, copy.Id, [new Slot("Middle", "", "Mouse:Middle", "Copy", "")]);
        Check(ProfileStore.ResolveForExecutable(doc, @"C:\Apps\speed.exe").Profile.PointerSpeed == 20,
            "CRUD must preserve the pointer speed.");
        var roundTrip = ProfileStore.ValidateAndNormalize(JsonSerializer.Deserialize<ProfileDocument>(JsonSerializer.Serialize(doc))!);
        Check(ProfileStore.GetByIdOrDefault(roundTrip, copy.Id).PointerSpeed == 20, "JSON round trip lost the pointer speed.");

        foreach (int invalid in new[] { 0, 21, -5 })
        {
            bool rejected = false;
            try { ProfileStore.UpdatePointerSpeed(doc, copy.Id, invalid); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Invalid saved speed was accepted.");
        }

        bool failWrite = true;
        current = 10;
        using (var controller = new PointerSpeedController(() => current, speed =>
        {
            if (failWrite) throw new System.ComponentModel.Win32Exception("Simulated failure");
            current = speed;
        }))
        {
            try { controller.Apply(6, true); }
            catch (System.ComponentModel.Win32Exception) { }
            Check(controller.AppliedSpeed == null && current == 10, "A failed write was treated as applied.");
            failWrite = false;
            controller.Apply(6, true);
            controller.Restore();
            Check(current == 10, "Retry after a failed write lost the baseline.");
        }
    }
}
