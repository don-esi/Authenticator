using System.Windows.Controls.Primitives;

namespace Authenticator;

public partial class ConsolidateWindow
{
    private async Task BuildSuggestedAsync(List<VaultItem> filtered, int gen)
    {
        ClearPasswordBoxes();
        SuggestedPanel.Children.Clear();
        var idSet = filtered.Select(i => i.Id).ToHashSet();
        var snapshot = _items;
        var groups = await Task.Run(() =>
            VaultImportService.BuildSuggestedGroups(snapshot)
                .Select(g => new ConsolidateSuggestGroup
                {
                    Key = g.Key,
                    Label = g.Label,
                    IsExactHost = g.IsExactHost,
                    Items = g.Items.Where(i => idSet.Contains(i.Id)).ToList()
                })
                .Where(g => g.Items.Count >= 2)
                .ToList());

        if (IsSurfaceStale(gen))
            return;

        if (groups.Count == 0)
        {
            SuggestedPanel.Children.Add(new TextBlock
            {
                Text = "No username+host duplicates — try Board or Select.",
                Foreground = (Brush)FindResource("SecondaryTextBrush"),
                Margin = new Thickness(4), TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        var cardsSinceYield = 0;
        foreach (var group in groups)
        {
            if (IsSurfaceStale(gen))
                return;

            var suggested = VaultConsolidateHints.SuggestSurvivor(group.Items);
            var section = new Border { Style = (Style)FindResource("DialogCard"), Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(12) };
            var stack = new StackPanel();
            var groupItems = group.Items.ToList();

            stack.Children.Add(new TextBlock
            {
                Text = group.Label + (group.IsExactHost ? "" : " · related hosts"),
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var flow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Top
            };
            var allow = group.Items.Select(i => i.Id).ToHashSet();

            var wrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Top };
            foreach (var item in group.Items)
            {
                wrap.Children.Add(CreateCard(item, allow, suggested?.Id, compact: true, showAutomerge: false));
                cardsSinceYield++;
                if (cardsSinceYield >= CardBuildBatchSize)
                {
                    cardsSinceYield = 0;
                    await YieldUiAsync();
                    if (IsSurfaceStale(gen))
                        return;
                }
            }

            flow.Children.Add(wrap);

            if (suggested is not null)
            {
                var donors = groupItems.Where(i => i.Id != suggested.Id).ToList();
                var selection = VaultConsolidateHints.BuildAutomergeSelection(suggested, donors);
                flow.Children.Add(new TextBlock
                {
                    Text = "→",
                    FontSize = 26,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 8, 10),
                    Foreground = (Brush)FindResource("BrandBlueBrush")
                });
                var survivorId = suggested.Id;
                var donorIds = donors.Select(d => d.Id).ToList();
                flow.Children.Add(ConsolidateSuggestPreview.BuildResultCard(
                    this,
                    suggested,
                    donors,
                    selection,
                    _showPasswords,
                    onAccept: () => AcceptSuggestedMergeAsync(survivorId, donorIds, selection),
                    onEdit: () => EditSuggestedMergeAsync(survivorId, donorIds, selection),
                    registerPasswordBox: RegisterPasswordBox));
            }

            stack.Children.Add(flow);
            section.Child = stack;
            SuggestedPanel.Children.Add(section);
            await YieldUiAsync();
            if (IsSurfaceStale(gen))
                return;
        }
    }

    private async Task BuildBoardAsync(List<VaultItem> filtered, int gen)
    {
        ClearPasswordBoxes();
        BoardPanel.Children.Clear();
        var snapshot = filtered.ToList();
        var suggestById = await Task.Run(() =>
        {
            var map = new Dictionary<Guid, Guid>();
            foreach (var group in VaultImportService.BuildSuggestedGroups(snapshot))
            {
                var s = VaultConsolidateHints.SuggestSurvivor(group.Items);
                if (s is null) continue;
                foreach (var i in group.Items)
                    map[i.Id] = s.Id;
            }
            return map;
        });

        if (IsSurfaceStale(gen))
            return;

        var ordered = snapshot.OrderBy(i => i.Title, StringComparer.OrdinalIgnoreCase).ToList();
        var cardsSinceYield = 0;
        foreach (var item in ordered)
        {
            if (IsSurfaceStale(gen))
                return;

            Guid? peerSuggest = suggestById.TryGetValue(item.Id, out var sid) ? sid : null;
            // Compact summary cards — full TextBox editors only on expand. Board WrapPanel does not virtualize.
            BoardPanel.Children.Add(CreateCard(item, null, peerSuggest, compact: true));
            cardsSinceYield++;
            if (cardsSinceYield >= CardBuildBatchSize)
            {
                cardsSinceYield = 0;
                await YieldUiAsync();
            }
        }
    }

    private async Task BuildSelectAsync(List<VaultItem> filtered, int gen)
    {
        var snapshot = filtered.ToList();
        var rows = await Task.Run(() =>
        {
            var suggestById = new Dictionary<Guid, Guid>();
            foreach (var group in VaultImportService.BuildSuggestedGroups(snapshot))
            {
                var s = VaultConsolidateHints.SuggestSurvivor(group.Items);
                if (s is null) continue;
                foreach (var i in group.Items)
                    suggestById[i.Id] = s.Id;
            }

            return snapshot.Select(i =>
            {
                var row = SelectRow.From(i, showPasswords: false);
                row.IsSuggestedSurvivor = suggestById.TryGetValue(i.Id, out var sid) && sid == i.Id;
                row.Suggestion = row.IsSuggestedSurvivor
                    ? "Automerge"
                    : suggestById.ContainsKey(i.Id) ? "→ merge" : "";
                return row;
            }).ToList();
        });

        if (IsSurfaceStale(gen))
            return;

        await YieldUiAsync();
        if (IsSurfaceStale(gen))
            return;

        _selectRows = rows;
        ApplySelectSort();
        SelectList.ItemsSource = null;
        SelectList.ItemsSource = _selectRows;
        UpdateSortHeaderGlyphs();
        SelectHint.Text = "Select 2+ to Merge · Automerge = suggested Accept/Edit · Del Delete";
    }

    private void ApplySelectSort()
    {
        int Cmp(SelectRow a, SelectRow b)
        {
            var cmp = _sortField switch
            {
                "Username" => string.Compare(a.Username, b.Username, StringComparison.OrdinalIgnoreCase),
                "Password" => string.Compare(a.PasswordPlain, b.PasswordPlain, StringComparison.Ordinal),
                "Host" => string.Compare(a.Host, b.Host, StringComparison.OrdinalIgnoreCase),
                "Providers" => string.Compare(a.Providers, b.Providers, StringComparison.OrdinalIgnoreCase),
                "Created" => DateTime.Compare(a.CreatedAt, b.CreatedAt),
                "Updated" => DateTime.Compare(a.ModifiedAt ?? a.CreatedAt, b.ModifiedAt ?? b.CreatedAt),
                "Suggestion" => string.Compare(a.Suggestion, b.Suggestion, StringComparison.OrdinalIgnoreCase),
                _ => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase)
            };
            return _sortDir == ListSortDirection.Ascending ? cmp : -cmp;
        }
        _selectRows.Sort(Cmp);
    }

    private static string ShortTitle(VaultItem item)
    {
        var t = (item.Title ?? "").Trim();
        return string.IsNullOrEmpty(t) ? "(untitled)" : (t.Length <= 28 ? t : t[..25] + "…");
    }

    private void SortHeader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not GridViewColumnHeader { Tag: string field }) return;
        if (string.Equals(_sortField, field, StringComparison.OrdinalIgnoreCase))
            _sortDir = _sortDir == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        else { _sortField = field; _sortDir = ListSortDirection.Ascending; }
        ApplySelectSort();
        SelectList.ItemsSource = null;
        SelectList.ItemsSource = _selectRows;
        UpdateSortHeaderGlyphs();
    }

    private void UpdateSortHeaderGlyphs()
    {
        foreach (var col in SelectGridView.Columns)
        {
            if (col.Header is not GridViewColumnHeader header || header.Tag is not string field) continue;
            header.Content = string.Equals(field, _sortField, StringComparison.OrdinalIgnoreCase)
                ? field + (_sortDir == ListSortDirection.Ascending ? " ▲" : " ▼")
                : field;
        }
    }
    private Border CreateCard(
        VaultItem item,
        HashSet<Guid>? allowDropFromGroup,
        Guid? suggestedSurvivorId,
        bool compact = false,
        bool showAutomerge = true)
    {
        var isSuggested = suggestedSurvivorId is Guid sid && sid == item.Id;
        var card = CreateCardChrome(item, isSuggested);
        card.Child = compact
            ? BuildCompactCardBody(item, allowDropFromGroup, suggestedSurvivorId, isSuggested, card, showAutomerge)
            : BuildEditableCardBody(item, allowDropFromGroup, suggestedSurvivorId, isSuggested, showAutomerge);
        AttachCardDragDrop(card, item, allowDropFromGroup);
        return card;
    }

    private Border CreateCardChrome(VaultItem item, bool isSuggested) =>
        new()
        {
            Margin = new Thickness(0, 0, 10, 10),
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("SecondaryBackgroundBrush"),
            BorderBrush = isSuggested
                ? (Brush)FindResource("BrandBlueBrush")
                : (Brush)FindResource("BorderBrushColor"),
            BorderThickness = new Thickness(isSuggested ? 2 : 1),
            AllowDrop = true,
            Tag = item.Id,
            ToolTip = "Double-click to edit fields"
        };

    /// <summary>
    /// Board mode: a few TextBlocks + actions. Avoids ~8 TextBox trees per item on a non-virtualizing WrapPanel.
    /// </summary>
    private UIElement BuildCompactCardBody(
        VaultItem item,
        HashSet<Guid>? allowDropFromGroup,
        Guid? suggestedSurvivorId,
        bool isSuggested,
        Border card,
        bool showAutomerge = true)
    {
        var body = new StackPanel { Width = 220 };
        AddSuggestionBanner(body, suggestedSurvivorId, isSuggested);
        body.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(item.Title) ? "(untitled)" : item.Title,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        body.Children.Add(new TextBlock
        {
            Text = item.Username ?? "",
            FontSize = 12,
            Foreground = (Brush)FindResource("SecondaryTextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0)
        });
        var host = VaultDomain.NormalizeDomain(item.Url) ?? item.Url ?? "";
        if (!string.IsNullOrEmpty(host))
        {
            body.Children.Add(new TextBlock
            {
                Text = host,
                FontSize = 11,
                Foreground = (Brush)FindResource("SecondaryTextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        body.Children.Add(new TextBlock
        {
            Text = $"Updated {VaultConsolidateHints.FormatTimestampLocal(item.ModifiedAt ?? item.CreatedAt)}",
            FontSize = 11,
            FontWeight = isSuggested ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = isSuggested
                ? (Brush)FindResource("BrandBlueBrush")
                : (Brush)FindResource("SecondaryTextBrush"),
            Margin = new Thickness(0, 4, 0, 0)
        });

        var providers = VaultConsolidateHints.FormatProviderTrail(item);
        if (!string.IsNullOrEmpty(providers))
        {
            body.Children.Add(new TextBlock
            {
                Text = providers,
                Margin = new Thickness(0, 6, 0, 0),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("BrandBlueBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        body.Children.Add(BuildCardActions(item, allowDropFromGroup, isSuggested, showAutomerge));

        var expandBtn = new Button
        {
            Content = "Expand",
            Style = (Style)FindResource("TextActionButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(0, 6, 0, 0),
            FontSize = 12,
            ToolTip = "Show editable fields"
        };
        expandBtn.Click += (_, e) =>
        {
            e.Handled = true;
            ExpandCard(card, item, allowDropFromGroup, suggestedSurvivorId, isSuggested, showAutomerge);
        };
        body.Children.Add(expandBtn);

        card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2 || _closing)
                return;
            e.Handled = true;
            ExpandCard(card, item, allowDropFromGroup, suggestedSurvivorId, isSuggested, showAutomerge);
        };
        return body;
    }

    private void ExpandCard(
        Border card,
        VaultItem item,
        HashSet<Guid>? allowDropFromGroup,
        Guid? suggestedSurvivorId,
        bool isSuggested,
        bool showAutomerge)
    {
        if (_closing) return;
        card.Child = BuildEditableCardBody(item, allowDropFromGroup, suggestedSurvivorId, isSuggested, showAutomerge);
        card.ToolTip = null;
        if (_showPasswords)
            ApplyPasswordRevealToVisible();
    }

    private UIElement BuildEditableCardBody(
        VaultItem item,
        HashSet<Guid>? allowDropFromGroup,
        Guid? suggestedSurvivorId,
        bool isSuggested,
        bool showAutomerge = true)
    {
        var providers = VaultConsolidateHints.FormatProviderTrail(item);
        var body = new StackPanel { Width = 220 };
        AddSuggestionBanner(body, suggestedSurvivorId, isSuggested);

        body.Children.Add(new TextBlock
        {
            Text = $"Created {VaultConsolidateHints.FormatTimestampLocal(item.CreatedAt)}",
            FontSize = 11,
            Foreground = (Brush)FindResource("SecondaryTextBrush")
        });
        body.Children.Add(new TextBlock
        {
            Text = $"Updated {VaultConsolidateHints.FormatTimestampLocal(item.ModifiedAt ?? item.CreatedAt)}",
            FontSize = 11,
            FontWeight = isSuggested ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = isSuggested
                ? (Brush)FindResource("BrandBlueBrush")
                : (Brush)FindResource("SecondaryTextBrush"),
            Margin = new Thickness(0, 0, 0, 4)
        });

        TextBox AddField(string label, string? value, Action<string> assign, bool password = false)
        {
            body.Children.Add(new TextBlock
            {
                Text = label, FontSize = 11,
                Foreground = (Brush)FindResource("SecondaryTextBrush"),
                Margin = new Thickness(0, body.Children.Count == 0 ? 0 : 6, 0, 2)
            });
            var plain = value ?? "";
            // Password fields start masked; Reveal only unmasks cards in the viewport.
            var passwordState = password ? new ConsolidatePasswordFieldState { Plain = plain } : null;
            var box = new TextBox
            {
                Text = password && plain.Length > 0
                    ? new string('•', Math.Min(12, Math.Max(4, plain.Length)))
                    : plain,
                Style = (Style)FindResource("DialogInput"),
                Tag = passwordState as object ?? plain,
                Padding = new Thickness(6, 4, 6, 4),
                FontFamily = password ? new FontFamily("Consolas") : FontFamily
            };

            void Commit()
            {
                var text = box.Text;
                if (password && passwordState is not null)
                {
                    if (!_showPasswords && text.All(c => c == '•'))
                        text = passwordState.Plain;
                    else
                        passwordState.Plain = text;
                }
                assign(text);
            }

            box.LostKeyboardFocus += async (_, _) =>
            {
                if (_closing)
                    return;
                Commit();
                if (password && passwordState is not null && !_showPasswords)
                {
                    var p = passwordState.Plain;
                    box.Text = p.Length == 0 ? "" : new string('•', Math.Min(12, Math.Max(4, p.Length)));
                }
                await SaveItemFieldsAsync(item);
            };
            box.GotKeyboardFocus += (_, _) =>
            {
                if (_closing)
                    return;
                if (password && passwordState is not null && !_showPasswords)
                    box.Text = passwordState.Plain;
            };
            box.KeyDown += async (_, e) =>
            {
                if (_closing || e.Key != Key.Enter)
                    return;
                Commit();
                await SaveItemFieldsAsync(item);
                if (!_closing)
                    Keyboard.ClearFocus();
                e.Handled = true;
            };
            body.Children.Add(box);
            if (password)
                RegisterPasswordBox(box);
            return box;
        }

        AddField("Title", item.Title, v => item.Title = v);
        AddField("Username", item.Username, v => item.Username = v);
        AddField("Password", item.Password, v => item.Password = v, password: true);
        AddField("URL", item.Url, v => item.Url = v);

        if (!string.IsNullOrEmpty(providers))
        {
            body.Children.Add(new TextBlock
            {
                Text = providers, Margin = new Thickness(0, 8, 0, 0), FontSize = 11,
                FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("BrandBlueBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        body.Children.Add(BuildCardActions(item, allowDropFromGroup, isSuggested, showAutomerge));
        return body;
    }

    private void AddSuggestionBanner(StackPanel body, Guid? suggestedSurvivorId, bool isSuggested)
    {
        if (isSuggested)
        {
            body.Children.Add(new TextBlock
            {
                Text = "Base survivor",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("BrandBlueBrush"),
                Margin = new Thickness(0, 0, 0, 4)
            });
        }
        else if (suggestedSurvivorId is not null)
        {
            body.Children.Add(new TextBlock
            {
                Text = "Merge into suggested",
                FontSize = 11,
                Foreground = (Brush)FindResource("SecondaryTextBrush"),
                Margin = new Thickness(0, 0, 0, 4)
            });
        }
    }

    private StackPanel BuildCardActions(
        VaultItem item,
        HashSet<Guid>? allowDropFromGroup,
        bool isSuggested,
        bool showAutomerge = true)
    {
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 10, 0, 0)
        };
        if (showAutomerge && isSuggested && allowDropFromGroup is { Count: > 1 })
        {
            var autoBtn = new Button
            {
                Content = "Automerge",
                Style = (Style)FindResource("PrimaryButton"),
                Padding = new Thickness(8, 2, 8, 2),
                FontSize = 12,
                Margin = new Thickness(0, 0, 8, 0),
                ToolTip = "Review suggested merge — Accept or Edit"
            };
            autoBtn.Click += async (_, e) =>
            {
                e.Handled = true;
                var donors = allowDropFromGroup.Where(id => id != item.Id).ToList();
                await RunAutomergeAsync(item.Id, donors);
            };
            actions.Children.Add(autoBtn);
        }

        var deleteBtn = new Button
        {
            Content = "Delete", Style = (Style)FindResource("SecondaryButton"),
            Padding = new Thickness(8, 2, 8, 2), FontSize = 12,
            ToolTip = "Soft-delete this vault item"
        };
        deleteBtn.Click += async (_, e) => { e.Handled = true; await DeleteItemsAsync([item.Id]); };
        actions.Children.Add(deleteBtn);
        return actions;
    }

    private void AttachCardDragDrop(Border card, VaultItem item, HashSet<Guid>? allowDropFromGroup)
    {
        card.PreviewMouseLeftButtonDown += (s, e) =>
        {
            if (e.OriginalSource is DependencyObject d && FindAncestor<TextBox>(d) is not null)
            { _dragSourceId = null; return; }
            if (s is Border { Tag: Guid id }) _dragSourceId = id;
        };
        card.MouseMove += Card_MouseMove;
        card.DragOver += (_, e) =>
        {
            if (!TryGetDragId(e, out var src) || src == item.Id ||
                (allowDropFromGroup is not null && !allowDropFromGroup.Contains(src)))
            { e.Effects = DragDropEffects.None; e.Handled = true; return; }
            e.Effects = DragDropEffects.Move; e.Handled = true;
        };
        card.Drop += async (_, e) =>
        {
            if (!TryGetDragId(e, out var src) || src == item.Id) return;
            if (allowDropFromGroup is not null && !allowDropFromGroup.Contains(src)) return;
            e.Handled = true;
            await RunMergeAsync(item.Id, [src]);
        };
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private async Task SaveItemFieldsAsync(VaultItem item)
    {
        if (_closing)
            return;
        try
        {
            await _vault.SaveAsync(item, touchModifiedAt: true);
            if (_closing)
                return;
            _changedAny = true;
            if (IsLoaded)
                StatusText.Text = $"Saved \"{item.Title}\".";
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Consolidate inline save failed.", nameof(ConsolidateWindow));
            // Never modal-alert during teardown — that re-enters the dispatcher and freezes the app.
            if (!_closing && IsLoaded && IsVisible)
                AppDialog.Alert(this, ex.Message, "Save", AppDialogKind.Warning);
        }
    }

    private void Card_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragSourceId is null) return;
        if (sender is not Border border) return;
        if (e.OriginalSource is DependencyObject d && FindAncestor<TextBox>(d) is not null) return;
        DragDrop.DoDragDrop(border, new DataObject("VaultConsolidateItemId", _dragSourceId.Value), DragDropEffects.Move);
        _dragSourceId = null;
    }

    private static bool TryGetDragId(DragEventArgs e, out Guid id)
    {
        id = default;
        if (e.Data.GetDataPresent("VaultConsolidateItemId") && e.Data.GetData("VaultConsolidateItemId") is Guid g)
        { id = g; return true; }
        return false;
    }

}
