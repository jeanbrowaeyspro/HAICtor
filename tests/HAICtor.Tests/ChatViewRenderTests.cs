using System.Windows.Controls;
using System.Windows.Input;
using HAICtor.Chat;
using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Relay;
using HAICtor.Core.Settings;
using HAICtor.Core.Transcripts;
using HAICtor.Theming;
using static HAICtor.Tests.TranscriptLines;

namespace HAICtor.Tests;

/// <summary>Rendu hors écran du chat, en thème sombre et en français : fil, outil déplié, carte d'autorisation.</summary>
public sealed class ChatViewRenderTests
{
    [Theory]
    [InlineData(Key.Enter, ModifierKeys.None, true)]
    [InlineData(Key.Enter, ModifierKeys.Shift, false)]
    [InlineData(Key.Enter, ModifierKeys.Control, false)]
    [InlineData(Key.A, ModifierKeys.None, false)]
    public void Enter_alone_sends(Key key, ModifierKeys modifiers, bool sends) =>
        Assert.Equal(sends, ChatView.Sends(key, modifiers));

    [Theory]
    [InlineData(Key.System, Key.Enter, ModifierKeys.Alt, true)]
    [InlineData(Key.System, Key.Enter, ModifierKeys.Alt | ModifierKeys.Shift, false)]
    [InlineData(Key.System, Key.A, ModifierKeys.Alt, false)]
    [InlineData(Key.Enter, Key.None, ModifierKeys.None, false)]
    public void Alt_Enter_breaks_line(Key key, Key systemKey, ModifierKeys modifiers, bool breaks) =>
        Assert.Equal(breaks, ChatView.BreaksLine(key, systemKey, modifiers));

    [Fact]
    public void Tab_and_right_arrow_take_the_suggestion_only_into_the_empty_input()
    {
        UiThread.Run(() =>
        {
            var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
            chat.ApplyActivity(new SessionActivity(new HookSnapshot(SessionState.Finished, DateTimeOffset.Now, false))
            {
                Screen = new TerminalScreen("Lance les tests"),
            });
            var view = new ChatView { DataContext = chat };
            using var source = new System.Windows.Interop.HwndSource(
                new System.Windows.Interop.HwndSourceParameters("Essai suggestion") { Width = 640, Height = 700, WindowStyle = 0 })
            { RootVisual = view };
            UiThread.Render(view, 640, 700);

            void Press(Key key) => view.InputBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });

            view.InputBox.Focus();
            foreach (var key in new[] { Key.Tab, Key.Right })
            {
                chat.Draft = "";
                Press(key);
                Assert.Equal("Lance les tests", chat.Draft);
                Assert.Equal(chat.Draft.Length, view.InputBox.CaretIndex);
            }

            chat.Draft = "Autre";
            Press(Key.Right);
            Assert.Equal("Autre", chat.Draft);
        });
    }

    [Fact]
    public void Chat_RendersThreadToolAndPermissionDarkAndFrench()
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;

        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
                chat.Apply(new[]
                {
                    Prompt("Liste les fichiers du dossier", 1),
                    Assistant("tool_use", 100, 2, blocks: [TextBlock("Je **regarde** le dossier."), ToolUse("t1", "Bash", new { command = "dir" })]),
                    ToolResult("t1", seconds: 3, text: "a.txt"),
                }.SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true)).ToList(), restarted: true);
                chat.Apply([new TranscriptEntry(TranscriptEntryKind.Notice, DateTimeOffset.Now, TranscriptEntries.InterruptedNotice, "")], false);
                chat.ApplyRelay(new HookSnapshot(SessionState.Running, null, PermissionPending: true),
                    [RelayPermission.FromHookInput(RelayInputs.Permission(), "p1", DateTimeOffset.Now, 1)!]);

                var view = new ChatView { DataContext = chat };
                var host = new Border { Child = view };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");

                var image = UiThread.Render(host, 640, 700, Path.Combine(captures, "chat_dark.png"));
                Assert.True(UiThread.Luminance(image, 630, 300) < 80, "le fond doit être sombre");
                var texts = SubagentsPanelRenderTests.VisibleTexts(host);
                // Outils hors du fil : seulement dans l'onglet Commandes.
                Assert.DoesNotContain("Bash", texts);
                Assert.DoesNotContain("dir", texts);
                Assert.DoesNotContain("1 commande", texts);
                // Texte à la taille de base du chat.
                var prompt = Descendants<TextBox>(host).Single(box => box.Text == "Liste les fichiers du dossier");
                Assert.Equal(ChatText.Size, prompt.FontSize);
                var reply = Descendants<MarkdownViewer>(host).Single();
                Assert.Equal(ChatText.Size, reply.FontSize);
                Assert.Equal(ChatText.LineHeight, reply.Document.LineHeight);
                Assert.Equal(ChatText.Size, view.InputBox.FontSize);
                Assert.Equal(ChatText.Size, view.InputHint.FontSize);
                // Saisie : fond plus clair que le panneau en thème sombre, blanc en thème clair.
                var input = view.InputBox.TranslatePoint(new System.Windows.Point(view.InputBox.ActualWidth - 20, 6), host);
                Assert.True(UiThread.Luminance(image, (int)input.X, (int)input.Y) > UiThread.Luminance(image, 630, 300) + 10,
                    "la saisie doit ressortir du fond sombre");
                theme.Apply(ThemeChoice.Light);
                var light = new Border { Child = new ChatView { DataContext = chat } };
                Assert.Equal(255, UiThread.Luminance(UiThread.Render(light, 640, 700, Path.Combine(captures, "chat_light.png")),
                    (int)input.X, (int)input.Y));
                theme.Apply(ThemeChoice.Dark);
                Assert.Contains("Interrompu par l'utilisateur", texts);
                Assert.Contains("Autoriser", texts);
                Assert.Contains("Toujours autoriser", texts);
                Assert.Contains("Refuser", texts);
                Assert.Contains("Envoyer", texts);
                Assert.Contains("Message à l'agent", texts);
                Assert.DoesNotContain("L'agent pose une question dans le terminal.", texts);

                // Réponse donnée : la carte quitte le chat.
                chat.Permissions[0].AllowCommand.Execute(null);
                chat.ApplyActivity(new SessionActivity(new HookSnapshot(SessionState.Running, null, false, Question: true)));
                chat.Draft = "Suite";
                UiThread.Render(host, 640, 700, Path.Combine(captures, "chat_question_dark.png"));
                texts = SubagentsPanelRenderTests.VisibleTexts(host);
                Assert.DoesNotContain("Autoriser", texts);
                Assert.DoesNotContain("Message à l'agent", texts);
                Assert.Contains("L'agent pose une question dans le terminal.", texts);

                // Saisie vide à la fin d'un tour : la suggestion de Claude Code remplace l'invitation.
                chat.Draft = "";
                chat.ApplyActivity(new SessionActivity(new HookSnapshot(SessionState.Finished, DateTimeOffset.Now, false))
                {
                    Screen = new TerminalScreen("Lance les tests"),
                });
                UiThread.Render(host, 640, 700, Path.Combine(captures, "chat_suggestion_dark.png"));
                texts = SubagentsPanelRenderTests.VisibleTexts(host);
                Assert.Contains("Lance les tests", texts);
                Assert.DoesNotContain("Message à l'agent", texts);
                Assert.DoesNotContain("Interrompre", texts); // seulement la croix de la saisie

                // Tour en cours : ligne d'activité sous le fil, avec la tâche en cours, sans second Interrompre.
                var task = new TranscriptTask("1", "Doc", "Lancement de la doc", TranscriptTaskStatus.InProgress);
                chat.ApplyActivity(new SessionActivity(new HookSnapshot(SessionState.Running, DateTimeOffset.Now, false),
                    new TranscriptSnapshot(SessionState.Running, null, null, 200_000, [], [task]) { TurnOutputTokens = 1200 })
                {
                    Screen = new TerminalScreen(InputBox: true),
                });
                UiThread.Render(host, 640, 700, Path.Combine(captures, "chat_working_dark.png"));
                texts = SubagentsPanelRenderTests.VisibleTexts(host);
                Assert.Contains(texts, line => line.StartsWith("L'agent travaille…", StringComparison.Ordinal) && line.EndsWith("↓ 1.2k jetons", StringComparison.Ordinal));
                Assert.Contains("Lancement de la doc", texts);
                Assert.DoesNotContain("Interrompre", texts); // seulement la croix de la saisie
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    [Fact]
    public void Terminal_menu_RendersAsCardWithOneButtonPerChoice()
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;

        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
                chat.ApplyActivity(new SessionActivity(new HookSnapshot(SessionState.WaitingForInput, null, false))
                {
                    Screen = TerminalScreen.Read([new(" Accessing workspace:"), new(""), new(" Quick safety check: do you trust this folder?"),
                        new(""), new(" ❯ No, exit"), new("   Yes, I trust this folder"), new(""), new(" Enter to confirm · Esc to cancel")]),
                });
                var host = new Border { Child = new ChatView { DataContext = chat } };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");

                UiThread.Render(host, 640, 700, Path.Combine(captures, "chat_terminal_menu_dark.png"));
                var texts = SubagentsPanelRenderTests.VisibleTexts(host);
                Assert.Contains("No, exit", texts);
                Assert.Contains("Yes, I trust this folder", texts);
                Assert.Contains("Répondre dans le terminal", texts);
                Assert.DoesNotContain("L'agent pose une question dans le terminal.", texts);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    [Fact]
    public void Attachments_RenderInInputAndBubble()
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;

        UiThread.Run(() =>
        {
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder(), new PastedImageFolder(Path.Combine(temp.Path, "attachments")));
                // Image collée (sans texte) : enregistrée en PNG et jointe ; fichiers déposés : joints ; texte : collé.
                var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(4, 4, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, new byte[64], 16);
                var pasted = new System.Windows.DataObject();
                pasted.SetData(System.Windows.DataFormats.Bitmap, bitmap);
                Assert.True(AttachmentInput.Attach(chat, pasted));
                var withText = new System.Windows.DataObject();
                withText.SetData(System.Windows.DataFormats.Bitmap, bitmap);
                withText.SetText("texte");
                Assert.False(AttachmentInput.Attach(chat, withText));
                var pdf = Path.Combine(temp.Path, "plan de masse.pdf");
                Assert.True(AttachmentInput.Attach(chat, new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, new[] { pdf })));
                var image = chat.Attachments[0].Path;
                Assert.True(File.Exists(image));
                Assert.StartsWith(Path.Combine(temp.Path, "attachments"), image);

                chat.Apply([new TranscriptEntry(TranscriptEntryKind.Prompt, DateTimeOffset.Now, null, ChatMessage.Compose("Regarde", [image, pdf]))], true);

                var view = new ChatView { DataContext = chat };
                var host = new Border { Child = view };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");
                UiThread.Render(host, 640, 500, Path.Combine(captures, "chat_attachments_dark.png"));

                var texts = SubagentsPanelRenderTests.VisibleTexts(host);
                Assert.Equal(2, texts.Count(text => text == "plan de masse.pdf"));
                Assert.Single(Descendants<TextBox>(host), box => box.Text == "Regarde");
                var previews = Descendants<System.Windows.Controls.Image>(host).Where(Shown).ToList();
                Assert.Equal([56.0, 160.0], previews.Select(preview => preview.ActualHeight).Order());
                Assert.All(previews, preview => Assert.NotNull(preview.Source));
                // Croix seulement dans la saisie.
                Assert.Equal(2, Descendants<Button>(host).Count(button => button.Name == "RemoveButton" && Shown(button)));
                Assert.Equal(2, Descendants<Button>(view.AttachmentList).Count(Shown));

                Descendants<Button>(view.AttachmentList).First(Shown).Command.Execute(null);
                Assert.Equal([pdf], chat.Attachments.Select(attachment => attachment.Path));
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
            }
        });
    }

    /// <summary>Résumé de compactage : replié sur deux lignes terminées par "...", déplié d'un clic.</summary>
    [Fact]
    public void Summary_ShowsTwoLinesThenWholeTextOnClick()
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;
        var summary = string.Join("\n\n", Enumerable.Range(1, 40).Select(i => $"Point {i} du résumé de la session précédente, avec ses détails."));

        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
                chat.Apply([new TranscriptEntry(TranscriptEntryKind.Summary, DateTimeOffset.Now, TranscriptEntries.CompactedNotice, summary)], true);
                var item = Assert.IsType<ChatSummaryItem>(Assert.Single(chat.Items));
                Assert.False(item.IsExpanded);
                Assert.StartsWith("Point 1 du résumé de la session précédente, avec ses détails. Point 2", item.Preview);

                var host = new Border { Child = new ChatView { DataContext = chat } };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");
                UiThread.Render(host, 640, 700, Path.Combine(captures, "chat_summary_dark.png"));
                Assert.Contains("Conversation compactée", SubagentsPanelRenderTests.VisibleTexts(host));
                var preview = Descendants<TextBlock>(host).Single(block => block.Name == "Preview");
                Assert.True(Shown(preview));
                Assert.Equal(ChatText.SummaryPreviewHeight, preview.ActualHeight, 1);
                var full = Descendants<TextBox>(host).Single(box => box.Name == "Full");
                Assert.False(Shown(full));

                item.ToggleCommand.Execute(null);
                UiThread.Render(host, 640, 700, Path.Combine(captures, "chat_summary_open_dark.png"));
                Assert.False(Shown(preview));
                Assert.True(Shown(full));
                Assert.Equal(summary, full.Text);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    [Fact]
    public void Question_card_renders_choices_and_plan_dark_and_light()
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;
        const string questions = """
            {"questions":[{"question":"Quelle base de données ?","header":"Base","multiSelect":false,"options":[
              {"label":"SQLite (Recommended)","description":"Un fichier, rien à installer."},{"label":"PostgreSQL","description":"Serveur à part."}]},
             {"question":"Quels outils installer ?","header":"Outils","multiSelect":true,"options":[
              {"label":"Git","description":"Versions"},{"label":"Docker","description":"Conteneurs"}]}]}
            """;

        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
                void Ask(string id, string tool, string input) => chat.ApplyRelay(
                    new HookSnapshot(SessionState.WaitingForInput, DateTimeOffset.Now, false, Question: true),
                    [RelayPermission.FromHookInput(RelayInputs.Permission(tool, false, input.ReplaceLineEndings("")), id, DateTimeOffset.Now, 1)!]);
                Ask("q1", QuestionTools.Ask, questions);
                var card = Assert.IsType<ChatQuestionItem>(Assert.Single(chat.Items));
                card.Questions[0].Options[0].PickCommand.Execute(null);
                card.Questions[1].Options[1].PickCommand.Execute(null);

                var host = new Border { Child = new ChatView { DataContext = chat } };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");
                UiThread.Render(host, 640, 700, Path.Combine(captures, "chat_question_card_dark.png"));
                var texts = SubagentsPanelRenderTests.VisibleTexts(host);
                foreach (var text in new[] { "Base", "Quelle base de données ?", "SQLite", "Recommandé", "Un fichier, rien à installer.", "Docker",
                             "Autre réponse", "Valider", "Répondre dans le terminal", "Annuler" })
                    Assert.Contains(text, texts);
                Assert.False(chat.TerminalQuestion);
                Assert.Equal([false, true], Descendants<CheckBox>(host).Where(Shown).Select(box => box.IsChecked == true));

                theme.Apply(ThemeChoice.Light);
                var light = new Border { Child = new ChatView { DataContext = chat } };
                light.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");
                UiThread.Render(light, 640, 700, Path.Combine(captures, "chat_question_card_light.png"));
                theme.Apply(ThemeChoice.Dark);

                Ask("q2", QuestionTools.Plan, """{"plan":"## Plan\n\n1. Lire le code\n2. Écrire les tests"}""");
                UiThread.Render(host, 640, 700, Path.Combine(captures, "chat_plan_card_dark.png"));
                texts = SubagentsPanelRenderTests.VisibleTexts(host);
                foreach (var text in new[] { "Plan à valider", "Voulez-vous continuer ?", "Oui, et accepter les modifications d'office",
                             "Oui, en validant chaque modification", "Dire à l'agent quoi changer" })
                    Assert.Contains(text, texts);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    [Fact]
    public void Enter_in_a_free_answer_moves_to_the_next_question_then_sends_the_card()
    {
        const string questions = """
            {"questions":[{"question":"Quelle base ?","header":"Base","multiSelect":false,"options":[{"label":"SQLite (Recommended)"},{"label":"PostgreSQL"}]},
             {"question":"Quels outils ?","header":"Outils","multiSelect":true,"options":[{"label":"Git"},{"label":"Docker"}]}]}
            """;
        UiThread.Run(() =>
        {
            var responder = new RecordingResponder();
            var chat = new ChatViewModel(new RecordingConsole(), responder);
            chat.ApplyRelay(new HookSnapshot(SessionState.WaitingForInput, DateTimeOffset.Now, false, Question: true),
                [RelayPermission.FromHookInput(RelayInputs.Permission(QuestionTools.Ask, false, questions.ReplaceLineEndings("")), "q1", DateTimeOffset.Now, 1)!]);
            var view = new ChatView { DataContext = chat };
            // Fenêtre jamais affichée (pas de WS_VISIBLE) : les champs peuvent prendre le focus clavier.
            using var source = new System.Windows.Interop.HwndSource(
                new System.Windows.Interop.HwndSourceParameters("Essai carte") { Width = 640, Height = 700, WindowStyle = 0 }) { RootVisual = view };
            UiThread.Render(view, 640, 700);
            var fields = Descendants<TextBox>(view).Where(box => box.Name == "Other").ToList();
            Assert.Equal(2, fields.Count);
            void Enter(TextBox field) => field.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });

            // Base répondue d'avance (choix recommandé), Outils non : Entrée passe au champ d'Outils.
            fields[0].Focus();
            Enter(fields[0]);
            Assert.True(fields[1].IsKeyboardFocused);
            Assert.Empty(responder.Calls);

            fields[1].Text = "Node";
            Enter(fields[1]);
            Assert.Equal("Node", (string?)System.Text.Json.Nodes.JsonNode.Parse(responder.Answers.Single().InputJson!)!["answers"]!["Quels outils ?"]);
        });
    }

    [Fact]
    public void User_bubbles_follow_chat_width_when_resized()
    {
        UiThread.Run(() =>
        {
            var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
            chat.Apply(new[]
            {
                Prompt("reprend", 1),
                Prompt(string.Join(" ", Enumerable.Repeat("texte long qui passe à la ligne", 12)), 2),
            }.SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true)).ToList(), restarted: true);
            // Messages lus dans la session : liens Modifier / Revenir ici sous la bulle, réservés même cachés.
            foreach (var prompt in chat.Items.OfType<ChatPromptItem>())
                prompt.EnableRewind("u", (_, _, _) => { }, _ => { });
            var host = new Border { Child = new ChatView { DataContext = chat } };

            (double Left, double Right)[] Bubbles(int width)
            {
                UiThread.Render(host, width, 700);
                return Descendants<Border>(host).Where(border => border.Name == "Bubble")
                    .Select(border => border.TranslatePoint(new System.Windows.Point(0, 0), host).X is var left
                        ? (Math.Round(left), Math.Round(left + border.ActualWidth)) : default).ToArray();
            }

            var wide = Bubbles(640);
            // Heure sous la bulle, à partir de son bord gauche, ou calée sur son bord droit si elle est plus large.
            var times = Descendants<TextBlock>(host).Where(text => text.Name == "SentTime")
                .Select(text => text.TranslatePoint(new System.Windows.Point(0, 0), host).X is var left
                    ? (Math.Round(left), Math.Round(left + text.ActualWidth)) : default).ToArray();
            var timeInfo = $"bulles {string.Join(" ", wide)} | heures {string.Join(" ", times)}";
            Assert.Equal(wide[1].Left + 4, times[1].Item1);
            Assert.True(times[0].Item1 == wide[0].Left + 4 || times[0].Item2 == wide[0].Right - 4, timeInfo);
            // Glissement du séparateur : largeur changée pas à pas.
            for (var width = 630; width > 360; width -= 10)
                Bubbles(width);
            var narrow = Bubbles(360);
            for (var width = 370; width < 640; width += 10)
                Bubbles(width);
            var wideAgain = Bubbles(640);
            var info = $"640 : {string.Join(" ", wide)} | 360 : {string.Join(" ", narrow)} | 640 : {string.Join(" ", wideAgain)}";
            Assert.True(wide.SequenceEqual(wideAgain), info);
            // Bulle courte à la largeur de son texte, pas à celle des liens dessous.
            Assert.True(wide[0].Right - wide[0].Left < 100, info);
            // Bulles calées à droite, la bulle longue tient dans la largeur étroite.
            Assert.True(narrow.All(bubble => bubble.Right == narrow[0].Right) && narrow[1].Left >= 80, info);
            Assert.True(narrow[0].Right - narrow[0].Left == wide[0].Right - wide[0].Left, info);
            // Chat plus étroit que les liens : la bulle reste calée à droite, les liens passent à la ligne.
            var tiny = Bubbles(260);
            Assert.True(tiny[0].Right == tiny[1].Right && tiny[0].Right - tiny[0].Left == wide[0].Right - wide[0].Left,$"{info} | 260 : {string.Join(" ", tiny)}");
        });
    }

    /// <summary>Élément affiché par son gabarit (le rendu hors écran laisse IsVisible à faux).</summary>
    private static bool Shown(System.Windows.UIElement element) => element.Visibility == System.Windows.Visibility.Visible;

    /// <summary>Éléments d'un type dans l'arbre visuel.</summary>
    [Fact]
    public void Files_sent_by_Claude_show_the_image_and_the_name_of_other_files()
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;
        var picture = Path.Combine(temp.Path, "capture.png");
        var document = Path.Combine(temp.Path, "rapport.pdf");
        File.WriteAllText(document, "%PDF");

        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Light);
            try
            {
                var square = new Border { Width = 300, Height = 120, Background = System.Windows.Media.Brushes.SteelBlue };
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(UiThread.Render(square, 300, 120)));
                using (var file = File.Create(picture))
                    encoder.Save(file);

                var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
                chat.Apply(new[]
                {
                    Prompt("Montre la capture", 1),
                    Assistant("tool_use", 100, 2, blocks: [ToolUse("t1", "SendUserFile",
                        new { files = new[] { picture, document }, caption = "Avant / après", status = "normal" })]),
                }.SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true)).ToList(), restarted: true);
                var host = new Border { Child = new ChatView { DataContext = chat } };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");

                UiThread.Render(host, 640, 500, Path.Combine(captures, "chat_sent_files.png"));
                var texts = SubagentsPanelRenderTests.VisibleTexts(host);
                Assert.Contains("Avant / après", texts);
                Assert.Contains("rapport.pdf", texts);
                var image = Descendants<Image>(host).Single(i => (string?)i.ToolTip == picture);
                Assert.Equal(300, image.ActualWidth, 0.5);
            }
            finally
            {
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    [Fact]
    public void Selection_across_bubbles_highlights_each_one_and_copies_the_displayed_text()
    {
        UiThread.Run(() =>
        {
            var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
            chat.Apply(new[]
            {
                Prompt("Première question", 1),
                Assistant("end_turn", 100, 2, blocks: [TextBlock("Réponse **en gras**.\n\nSecond paragraphe.")]),
                Prompt("Deuxième question", 3),
                Assistant("end_turn", 100, 4, blocks: [TextBlock("Dernière réponse.")]),
            }.SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true)).ToList(), restarted: true);
            var view = new ChatView { DataContext = chat };
            UiThread.Render(new Border { Child = view }, 640, 700);

            var prompts = chat.Items.OfType<ChatPromptItem>().ToList();
            var replies = chat.Items.OfType<ChatReplyItem>().ToList();
            var last = Descendants<MarkdownViewer>(view).Single(viewer => viewer.DataContext == replies[1]);
            var lastOffset = last.Document.ContentStart.GetOffsetToPosition(
                last.Document.ContentStart.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Forward).GetPositionAtOffset("Dernière".Length)!);
            view.Selection.Select(prompts[0], "Première ".Length, replies[1], lastOffset);

            Assert.True(view.Selection.SpansItems);
            Assert.Equal("question\r\n\r\nRéponse en gras.\r\nSecond paragraphe.\r\n\r\nDeuxième question\r\n\r\nDernière",
                view.Selection.Text());
            // Chaque bulle montre sa part sur le calque, même sans le focus, et la sélection de WPF reste vide.
            var firstBox = Descendants<TextBox>(view).Single(box => box.DataContext == prompts[0] && box.Text == "Première question");
            var secondBox = Descendants<TextBox>(view).Single(box => box.DataContext == prompts[1] && box.Text == "Deuxième question");
            var middle = Descendants<MarkdownViewer>(view).Single(viewer => viewer.DataContext == replies[0]);
            AssertMarked(view, firstBox, 1);
            AssertMarked(view, middle, 2);
            AssertMarked(view, secondBox, 1);
            AssertMarked(view, last, 1);
            Assert.Equal(5, view.Selection.Marks.Count);
            Assert.Equal("", firstBox.SelectedText);
            Assert.True(middle.Selection.IsEmpty);
            // Seule la fin de la première bulle est marquée.
            var firstMark = view.Selection.Marks.First();
            var start = firstBox.TransformToVisual(view.SelectionMarks).Transform(firstBox.GetRectFromCharacterIndex("Première ".Length).TopLeft);
            Assert.InRange(firstMark.Rect.Left, start.X - 1, start.X + 1);

            // Sélection dans l'autre sens : mêmes marques.
            var marks = view.Selection.Marks.Select(mark => mark.Rect).ToList();
            view.Selection.Select(replies[1], lastOffset, prompts[0], "Première ".Length);
            Assert.Equal(marks, view.Selection.Marks.Select(mark => mark.Rect));

            // Sélection revenue dans une seule bulle : celle de WPF, calque vide.
            view.Selection.Select(prompts[0], "Première ".Length, prompts[0], "Première question".Length);
            Assert.Empty(view.Selection.Marks);
            Assert.Equal("question", firstBox.SelectedText);
        });
    }

    [Fact]
    public void Selection_across_bubbles_marks_every_line_of_a_list_item_that_starts_with_code()
    {
        UiThread.Run(() =>
        {
            var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
            chat.Apply(new[]
            {
                Prompt("Question", 1),
                Assistant("end_turn", 100, 2, blocks: [TextBlock(
                    "- `FB_AxeLineaire` : les butées en cote (`ButeeInferieure` / `ButeeSuperieure`) sont maintenant calculées à partir des butées effectives, pour chaque borne physique, en tenant compte de la sortie de sa griffe.\n- Fin.")]),
            }.SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true)).ToList(), restarted: true);
            var view = new ChatView { DataContext = chat };
            UiThread.Render(new Border { Child = view }, 640, 700);

            var prompt = chat.Items.OfType<ChatPromptItem>().Single();
            var reply = chat.Items.OfType<ChatReplyItem>().Single();
            view.Selection.Select(prompt, 0, reply, int.MaxValue);

            var viewer = Descendants<MarkdownViewer>(view).Single(box => box.DataContext == reply);
            var document = viewer.Document;
            var first = document.ContentStart.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Forward);
            var item = (System.Windows.Documents.Paragraph)first.Paragraph!;
            var itemEnd = item.ContentEnd.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Backward);
            Assert.True(first.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward).Top
                < itemEnd.GetCharacterRect(System.Windows.Documents.LogicalDirection.Backward).Top - 1, "L'élément de liste doit tenir sur plusieurs lignes.");
            // Chaque ligne de l'élément est marquée : la première (qui commence par le code) comme la dernière.
            foreach (var (position, direction) in new[] { (first, System.Windows.Documents.LogicalDirection.Forward), (itemEnd, System.Windows.Documents.LogicalDirection.Backward) })
            {
                var character = position.GetCharacterRect(direction);
                var center = viewer.TransformToVisual(view.SelectionMarks).Transform(new System.Windows.Point(character.Left + (direction == System.Windows.Documents.LogicalDirection.Forward ? 2 : -2), character.Top + character.Height / 2));
                Assert.Contains(view.Selection.Marks, mark => mark.Rect.Contains(center));
            }
        });
    }

    /// <summary><paramref name="count"/> rectangles de la sélection dessinés sur la bulle <paramref name="box"/>.</summary>
    private static void AssertMarked(ChatView view, System.Windows.FrameworkElement box, int count)
    {
        var bounds = box.TransformToVisual(view.SelectionMarks).TransformBounds(new System.Windows.Rect(box.RenderSize));
        Assert.Equal(count, view.Selection.Marks.Count(mark => bounds.Contains(mark.Rect)));
    }

    internal static IEnumerable<T> Descendants<T>(System.Windows.DependencyObject parent) where T : System.Windows.DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                yield return match;
            foreach (var found in Descendants<T>(child))
                yield return found;
        }
    }
}
