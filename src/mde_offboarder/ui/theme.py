"""DPI awareness and Microsoft Fluent-inspired ttk theme configuration."""

from __future__ import annotations

import ctypes
import tkinter as tk
from tkinter import ttk


COLORS = {
    "bg": "#f1f5f9",
    "surface": "#ffffff",
    "header_bg": "#0f172a",
    "header_fg": "#f8fafc",
    "header_muted": "#cbd5e1",
    "border": "#cbd5e1",
    "text": "#0f172a",
    "muted": "#475569",
    "primary": "#0067b8",
    "primary_hover": "#005499",
    "danger": "#c42b1c",
    "danger_hover": "#9f2216",
    "success": "#107c41",
    "warning": "#b45309",
    "demo": "#6d28d9",
    "row_alt": "#f8fafc",
    "row_pending": "#fffbeb",
    "row_tagged": "#f1f5f9",
    "log_bg": "#0f172a",
    "log_fg": "#e2e8f0",
}


def enable_windows_dpi_awareness() -> None:
    """Enable crisp Per-Monitor / System DPI scaling on Windows."""
    try:
        ctypes.windll.shcore.SetProcessDpiAwareness(1)
    except Exception:
        try:
            ctypes.windll.user32.SetProcessDPIAware()
        except Exception:
            pass


def apply_theme(root: tk.Tk) -> ttk.Style:
    """Configure ttk styles and clean fonts on the root window."""
    root.configure(bg=COLORS["bg"])
    style = ttk.Style(root)
    try:
        style.theme_use("clam")
    except tk.TclError:
        pass

    base_font = ("Segoe UI", 9)
    bold_font = ("Segoe UI", 9, "bold")
    heading_font = ("Segoe UI", 10, "bold")

    style.configure(".", font=base_font, background=COLORS["bg"], foreground=COLORS["text"])
    style.configure("TFrame", background=COLORS["bg"])
    style.configure("Card.TFrame", background=COLORS["surface"], relief="solid", borderwidth=1)
    style.configure("TLabel", background=COLORS["bg"], foreground=COLORS["text"])
    style.configure("Card.TLabel", background=COLORS["surface"], foreground=COLORS["text"])
    style.configure("Muted.TLabel", background=COLORS["bg"], foreground=COLORS["muted"])
    style.configure("CardMuted.TLabel", background=COLORS["surface"], foreground=COLORS["muted"])
    style.configure("CardTitle.TLabel", background=COLORS["surface"], foreground=COLORS["text"], font=heading_font)
    style.configure("DangerCard.TLabel", background=COLORS["surface"], foreground=COLORS["danger"], font=bold_font)

    style.configure("TCheckbutton", background=COLORS["bg"], foreground=COLORS["text"])
    style.configure("Card.TCheckbutton", background=COLORS["surface"], foreground=COLORS["text"])
    style.configure("TLabelframe", background=COLORS["surface"], foreground=COLORS["text"])
    style.configure("TLabelframe.Label", background=COLORS["surface"], foreground=COLORS["text"], font=bold_font)

    style.configure(
        "TButton",
        padding=(8, 4),
        font=base_font,
    )
    style.configure(
        "Primary.TButton",
        background=COLORS["primary"],
        foreground="#ffffff",
        font=bold_font,
        padding=(10, 6),
        borderwidth=0,
    )
    style.map(
        "Primary.TButton",
        background=[("active", COLORS["primary_hover"]), ("disabled", "#94a3b8")],
        foreground=[("disabled", "#e2e8f0")],
    )

    style.configure(
        "Danger.TButton",
        background=COLORS["danger"],
        foreground="#ffffff",
        font=bold_font,
        padding=(10, 6),
        borderwidth=0,
    )
    style.map(
        "Danger.TButton",
        background=[("active", COLORS["danger_hover"]), ("disabled", "#94a3b8")],
        foreground=[("disabled", "#e2e8f0")],
    )

    style.configure(
        "Treeview",
        background=COLORS["surface"],
        fieldbackground=COLORS["surface"],
        foreground=COLORS["text"],
        rowheight=24,
        font=base_font,
    )
    style.configure(
        "Treeview.Heading",
        background="#e2e8f0",
        foreground=COLORS["text"],
        font=bold_font,
        padding=(6, 4),
    )
    style.map("Treeview", background=[("selected", "#dbeafe")], foreground=[("selected", "#0f172a")])
    return style
