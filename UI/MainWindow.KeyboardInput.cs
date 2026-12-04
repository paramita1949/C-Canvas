using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace ImageColorChanger.UI
{
    /// <summary>
    /// MainWindow 键盘输入入口
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>
        /// 主窗口键盘事件处理（新架构 V5.8.4.9）
        /// 统一由KeyboardShortcutManager处理，投影模式由全局热键处理
        /// </summary>
        private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // 窗口的隧道路由早于编辑框；IME 候选键不能先被全局导航/快捷键吞掉。
            if (e.Key == Key.ImeProcessed || IsLyricsImeCompositionActive()) return;
            if (_scoreCanvas != null) { _scoreCanvas.HandleKey(e); return; }
            if (TryHandleLyricsImageShortcut(e))
            {
                e.Handled = true;
                return;
            }
#if DEBUG
            // System.Diagnostics.Debug.WriteLine($" [KeyDown] Key={e.Key}, 投影={_projectionManager?.IsProjectionActive ?? false}");
#endif
            var key = ResolveEffectiveKey(e);
            LogBibleQuickLocateDebug(
                "WindowPreviewKeyDown",
                $"raw={e.Key}, effective={key}, mods={Keyboard.Modifiers}, handled={e.Handled}, focused={Keyboard.FocusedElement?.GetType().Name ?? "null"}");

            if (TryHandleProjectionVersePreviewConfirmCancelByKey(key))
            {
                e.Handled = true;
                LogBibleQuickLocateDebug("WindowPreviewKeyDown", $"handled projection verse preview key={key}");
                return;
            }

            if (key == Key.Escape && HideBibleHistoryPreviewPopup())
            {
                e.Handled = true;
                LogBibleQuickLocateDebug("WindowPreviewKeyDown", "handled Escape for bible history hover preview");
                return;
            }

            if (key == Key.Escape && HasAnyBibleVersePopupVisible())
            {
                HideBibleVersePopupIfVisible();
                e.Handled = true;
                LogBibleQuickLocateDebug("WindowPreviewKeyDown", "handled Escape for verse popup");
                return;
            }

            if (TryHandleBiblePopupOverlayNavigationKey(key))
            {
                e.Handled = true;
                LogBibleQuickLocateDebug("WindowPreviewKeyDown", $"handled bible popup overlay navigation key={key}");
                return;
            }

            if (await TryHandleBibleQuickLocationFromWindowAsync(key))
            {
                e.Handled = true;
                LogBibleQuickLocateDebug("WindowPreviewKeyDown", $"handled by TryHandleBibleQuickLocationFromWindowAsync, key={key}");
                return;
            }

            if (key == Key.F4 && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (TryToggleLiveCaptionOverlayByShortcut())
                {
                    e.Handled = true;
                    return;
                }
            }

            if (key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (ToggleAiAssistantPanelVisibilityByShortcut())
                {
                    e.Handled = true;
                    return;
                }
            }

            if (Keyboard.Modifiers == ModifierKeys.Control && (key == Key.C || key == Key.V))
            {
                if (IsNativeTextClipboardInput(Keyboard.FocusedElement as System.Windows.DependencyObject)) return;
                // 先消费路由再等待保存/复制，不能让同一按键继续冒泡并重复插入页面。
                if (CanHandleSlideClipboardShortcut(key, Keyboard.Modifiers))
                {
                    e.Handled = true;
                    await TryHandleSlideClipboardShortcutAsync(key, Keyboard.Modifiers);
                    return;
                }

                if (SlideListBox?.IsKeyboardFocusWithin == true)
                {
                    return;
                }

                if (ProjectTree?.IsKeyboardFocusWithin == true)
                {
                    if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase)
                    {
                        return;
                    }

                    if (key == Key.C)
                    {
                        bool copied = await TryCopySelectedTextProjectFromTreeAsync();
                        if (copied)
                        {
                            e.Handled = true;
                        }
                    }
                    return;
                }
            }

            if (_isLyricsMode && Keyboard.Modifiers == ModifierKeys.Control)
            {
                // 让歌词编辑框自身处理 Ctrl+C/X/V/A，避免发布版路由差异导致行为不一致。
                if (key == Key.C || key == Key.X || key == Key.V || key == Key.A)
                {
                    return;
                }
            }

            SyncProjectionNavigationHotKeys();

            if (TryHandleLyricsNavigationHotKeys(e))
            {
                e.Handled = true;
                return;
            }

            if (_keyboardShortcutManager != null && _keyboardShortcutManager.ShouldTextEditorHandle(e.Key))
            {
                return;
            }

            if (_keyboardShortcutManager != null)
            {
                bool handled = await _keyboardShortcutManager.HandleKeyAsync(e.Key, Keyboard.Modifiers);
                if (handled)
                {
                    e.Handled = true;
                }
            }

        }
    }
}

