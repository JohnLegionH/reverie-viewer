// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Core.Building;
using Viewer.Shell;

namespace Viewer.Godot;

public partial class S1Smoke
{
    // What one account typed or opened in a window that outlives the login is gone when another account takes its place:
    // the upload windows, the teleport coordinates and the find, replace and go-to boxes of the script and notecard editors.
    private async Task OtherAccountCheck()
    {
        var problems = new List<string>();
        var strings = StringTable.English();
        var teleport = new TeleportPanel(strings);
        var script = new ScriptEditorPanel(strings, 0);
        var notecard = new NotecardPanel(strings, 0);
        var images = new TextureUploadPanel(strings, true, () => null, () => Guid.Empty);
        var models = new ModelUploadPanel(strings, true, () => null, () => Guid.Empty, () => Guid.Empty);
        var edit = new EditPanel(strings, () => null);
        Control[] all = [teleport, script, notecard, images, models, edit];
        foreach (var c in all)
            AddChild(c);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        foreach (var box in edit.CoordinateBoxes)
            box.Value = 45.5;
        // and one already at 0 with something typed into it and not entered
        var typed = edit.CoordinateBoxes.First(b => b.MinValue <= 0);
        typed.Value = 0;
        string entered = "45.5";   // a number, not words for anyone
        typed.GetLineEdit().Text = entered;
        teleport.XSpin.Value = 11; teleport.YSpin.Value = 22; teleport.ZSpin.Value = 333;
        string typedPrivate = "private";
        script.FindField.Text = script.ReplaceField.Text = script.GoToField.Text = typedPrivate;
        notecard.FindField.Text = typedPrivate;
        images.Open(["private-picture.png"]);
        models.Show([("private-model.dae", ImportedModel.Refused(ModelRefusals.NoGeometry))]);
        var scale = (SpinBox)models.FindChild("scale", true, false);
        scale.Value = 7;
        int imageLines = images.Texts().Count;   // one for the file opened, then the cost line and the button
        if (imageLines != 3 || !models.Texts().Any(t => t.Contains("private")))
            problems.Add("the upload windows do not show what was opened: " + string.Join(" / ", images.Texts().Concat(models.Texts())));

        teleport.ForgetAccount();
        script.ForgetAccount();
        notecard.ForgetAccount();
        images.ForgetAccount();
        models.ForgetAccount();
        edit.ForgetAccount();
        // what is drawn, at once: a box whose value changed without its text shows the last account's number until something redraws it
        var drawn = edit.CoordinateBoxes.Select(b => (Box: b, b.GetLineEdit().Text)).Where(b => !b.Text.Contains(b.Box.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)) || b.Text.Contains("45.5")).ToArray();
        if (drawn.Length > 0)
            problems.Add($"{drawn.Length} Build coordinate boxes still show: {string.Join(", ", drawn.Select(d => d.Text))}");
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        if (teleport.XSpin.Value != 128 || teleport.YSpin.Value != 128 || teleport.ZSpin.Value != 30)
            problems.Add($"teleport coordinates kept: {teleport.XSpin.Value}, {teleport.YSpin.Value}, {teleport.ZSpin.Value}");
        foreach (var (name, field) in new[] { ("script find", script.FindField), ("script replace", script.ReplaceField), ("script go to", script.GoToField), ("notecard find", notecard.FindField) })
            if (field.Text.Length > 0)
                problems.Add($"{name} box kept '{field.Text}'");
        if (images.Texts().Count != 2)
            problems.Add("the image upload window kept what was opened: " + string.Join(" / ", images.Texts()));
        if (models.Texts().Any(t => t.Contains("private")) || Math.Abs(scale.Value - 1) > 0.001)
            problems.Add($"the model upload window kept what was opened (scale {scale.Value}): " + string.Join(" / ", models.Texts()));

        foreach (var c in all)
        {
            RemoveChild(c);
            c.QueueFree();
        }
        _result["other_account"] = new Dictionary<string, object?> { ["pass"] = problems.Count == 0, ["problems"] = problems };
        Log($"other account: {problems.Count} problems{(problems.Count > 0 ? ": " + string.Join(" | ", problems) : "")}");
        if (problems.Count > 0)
            _failures.Add("another account's windows: " + string.Join(" | ", problems));
    }
}
