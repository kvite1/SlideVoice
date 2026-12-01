# -*- coding: utf-8 -*-
"""
SlideVoice — приложение для озвучивания презентаций PowerPoint (.pptx)
для слабовидящих людей.

Внешний вид: чёрный фон, жёлтые акценты, своя верхняя панель окна,
скруглённые карточки, большие круглые кнопки.

Что умеет:
  * заставка: «SlideVoice» печатается по буквам и улетает в левый верхний угол;
  * вход и регистрация (пароли хранятся только в виде хэша);
  * профиль: смена имени, логина, e-mail и пароля;
  * настройки озвучки: скорость, громкость, голос, паузы между слайдами
    и между предложениями, чтение заметок, размер шрифта;
  * озвучивание презентации вслух и сохранение озвучки в WAV-файл
    с файлом таймингов слайдов;
  * доступность: крупный шрифт, высокий контраст, белая подсветка элемента
    в фокусе, голосовые подсказки, управление с клавиатуры (F1 — справка).

Запуск:  python slidevoice.py
Нужны библиотеки:  pip install -r requirements.txt
"""

import hashlib          # хэширование паролей
import json             # хранение пользователей в файле
import math             # для рисования скруглённых углов
import os
import queue            # очередь сообщений между потоками
import re
import secrets          # «соль» для пароля
import sys
import tempfile
import threading        # речь работает в отдельном потоке, окно не зависает
import time
import wave             # склейка WAV-файлов
from pathlib import Path

import tkinter as tk
from tkinter import filedialog, ttk

# ---------------------------------------------------------------------------
#  ЦВЕТА И ОБЩИЕ НАСТРОЙКИ
# ---------------------------------------------------------------------------
BLACK = "#000000"        # фон окна
BAR = "#0B0B0B"          # верхняя панель окна
SURFACE = "#111111"      # фон карточек
FIELD = "#050505"        # фон полей ввода
TRACK = "#333333"        # дорожка ползунков и полосы прогресса
YELLOW = "#FFD400"       # главный жёлтый
YELLOW_HOVER = "#FFE45E" # жёлтый при наведении мыши
YELLOW_DOWN = "#E0B800"  # жёлтый при нажатии
DIM = "#5C4C00"          # тёмно-жёлтая рамка карточек
WHITE = "#FFFFFF"        # цвет фокуса и основного текста
MUTED = "#D6D6D6"        # пояснения (всё ещё контрастно на чёрном)
RED = "#FF7A70"          # ошибки
FONT = "Segoe UI"        # шрифт Windows; на других системах подберётся похожий

APP_NAME = "SlideVoice"

DATA_DIR = Path.home() / "SlideVoice"
USERS_FILE = DATA_DIR / "users.json"

DEFAULT_SETTINGS = {
    "rate": 160,             # скорость речи
    "volume": 100,           # громкость, %
    "slide_pause": 2.0,      # пауза между слайдами, с
    "sentence_pause": 0.3,   # пауза между предложениями, с
    "voice_id": "",          # "" — голос системы по умолчанию
    "read_notes": True,      # читать заметки докладчика
    "read_numbers": True,    # говорить «Слайд 3 из 10»
    "hints": True,           # голосовые подсказки к кнопкам
    "font_scale": 1.0,       # размер шрифта
}

FONT_SCALES = [(1.0, "Крупный"), (1.2, "Очень крупный"), (1.4, "Огромный")]


# ---------------------------------------------------------------------------
#  ПОЛЬЗОВАТЕЛИ: регистрация, вход, смена пароля
# ---------------------------------------------------------------------------
def hash_password(password, salt):
    """Превращает пароль в хэш. Сам пароль нигде не сохраняется."""
    data = hashlib.pbkdf2_hmac("sha256", password.encode("utf-8"),
                               bytes.fromhex(salt), 100_000)
    return data.hex()


class UserStore:
    """Хранит пользователей в файле users.json."""

    def __init__(self, path=USERS_FILE):
        self.path = path
        self.users = {}
        self.load()

    def load(self):
        try:
            with open(self.path, "r", encoding="utf-8") as f:
                self.users = json.load(f)
        except (FileNotFoundError, json.JSONDecodeError):
            self.users = {}

    def save(self):
        self.path.parent.mkdir(parents=True, exist_ok=True)
        with open(self.path, "w", encoding="utf-8") as f:
            json.dump(self.users, f, ensure_ascii=False, indent=2)

    def register(self, name, login, email, password, password2):
        """Возвращает текст ошибки или None, если всё хорошо."""
        login = login.strip().lower()
        if not name.strip():
            return "Введите имя."
        if len(login) < 3:
            return "Логин должен быть не короче трёх символов."
        if login in self.users:
            return "Такой логин уже занят. Придумайте другой."
        if "@" not in email or "." not in email:
            return "Проверьте адрес электронной почты."
        if len(password) < 6:
            return "Пароль должен быть не короче шести символов."
        if password != password2:
            return "Пароли не совпадают."
        salt = secrets.token_hex(16)
        self.users[login] = {
            "name": name.strip(),
            "email": email.strip(),
            "salt": salt,
            "hash": hash_password(password, salt),
            "settings": dict(DEFAULT_SETTINGS),
        }
        self.save()
        return None

    def check(self, login, password):
        user = self.users.get(login.strip().lower())
        if not user:
            return False
        return hash_password(password, user["salt"]) == user["hash"]

    def change_password(self, login, old, new, new2):
        if not self.check(login, old):
            return "Текущий пароль введён неверно."
        if len(new) < 6:
            return "Новый пароль должен быть не короче шести символов."
        if new != new2:
            return "Новые пароли не совпадают."
        user = self.users[login]
        user["salt"] = secrets.token_hex(16)
        user["hash"] = hash_password(new, user["salt"])
        self.save()
        return None

    def update_profile(self, login, name, new_login, email):
        """Меняет имя, логин и почту. Возвращает (ошибка, итоговый логин)."""
        new_login = new_login.strip().lower()
        if not name.strip():
            return "Имя не может быть пустым.", login
        if len(new_login) < 3:
            return "Логин должен быть не короче трёх символов.", login
        if new_login != login and new_login in self.users:
            return "Такой логин уже занят.", login
        if "@" not in email or "." not in email:
            return "Проверьте адрес электронной почты.", login
        user = self.users.pop(login)
        user["name"] = name.strip()
        user["email"] = email.strip()
        self.users[new_login] = user
        self.save()
        return None, new_login


# ---------------------------------------------------------------------------
#  ЧТЕНИЕ ПРЕЗЕНТАЦИИ
# ---------------------------------------------------------------------------
def load_presentation(path):
    """Достаёт из .pptx заголовок, текст и заметки каждого слайда."""
    from pptx import Presentation   # импорт здесь, чтобы окно открывалось быстрее

    prs = Presentation(path)
    slides = []
    for slide in prs.slides:
        title = ""
        if slide.shapes.title is not None and slide.shapes.title.has_text_frame:
            title = slide.shapes.title.text_frame.text.strip()

        parts = []
        for shape in slide.shapes:
            if shape == slide.shapes.title:
                continue                            # заголовок уже взяли
            if shape.has_text_frame:
                text = shape.text_frame.text.strip()
                if text:
                    parts.append(text)
            if getattr(shape, "has_table", False) and shape.has_table:
                for row in shape.table.rows:        # текст из таблиц
                    cells = [c.text.strip() for c in row.cells if c.text.strip()]
                    if cells:
                        parts.append(", ".join(cells))

        notes = ""
        if slide.has_notes_slide:
            notes = slide.notes_slide.notes_text_frame.text.strip()

        slides.append({"title": title, "body": "\n".join(parts), "notes": notes})
    return slides


def slide_to_speech(slides, index, settings):
    """Собирает текст, который будет произнесён для слайда."""
    s = slides[index]
    pieces = []
    if settings["read_numbers"]:
        pieces.append(f"Слайд {index + 1} из {len(slides)}.")
    if s["title"]:
        pieces.append(s["title"] + ".")
    if s["body"]:
        pieces.append(s["body"])
    if settings["read_notes"] and s["notes"]:
        pieces.append("Заметки докладчика. " + s["notes"])
    if not s["title"] and not s["body"]:
        pieces.append("На этом слайде нет текста.")
    return " ".join(pieces)


def split_sentences(text):
    """Делит текст на предложения, чтобы делать между ними паузы."""
    text = text.replace("\n", ". ")
    parts = re.split(r"(?<=[.!?…])\s+", text)
    return [p.strip() for p in parts if p.strip(" .")]


def merge_wavs(files, pause_seconds, out_path):
    """
    Склеивает WAV-файлы слайдов в один, вставляя тишину между ними.
    Возвращает список времени начала каждого слайда (в секундах).
    """
    timings = []
    with wave.open(str(files[0]), "rb") as first:
        params = first.getparams()
    frame_bytes = params.sampwidth * params.nchannels
    silence = b"\x00" * int(params.framerate * pause_seconds) * frame_bytes

    with wave.open(str(out_path), "wb") as out:
        out.setparams(params)
        total_frames = 0
        for i, f in enumerate(files):
            timings.append(total_frames / params.framerate)
            with wave.open(str(f), "rb") as w:
                frames = w.readframes(w.getnframes())
            out.writeframes(frames)
            total_frames += len(frames) // frame_bytes
            if i < len(files) - 1:
                out.writeframes(silence)
                total_frames += len(silence) // frame_bytes
    return timings


def format_time(seconds):
    m, s = divmod(int(round(seconds)), 60)
    return f"{m:02d}:{s:02d}"


# ---------------------------------------------------------------------------
#  СИНТЕЗ РЕЧИ (работает в отдельном потоке)
# ---------------------------------------------------------------------------
class Speaker:
    """
    Все задания на речь кладутся в очередь и выполняются по одному
    в фоновом потоке. Окно в это время не зависает.
    Сообщения для окна (какой слайд читается, ошибки) кладутся в ui_queue.
    """

    def __init__(self, ui_queue):
        self.jobs = queue.Queue()
        self.ui = ui_queue
        self.settings = dict(DEFAULT_SETTINGS)
        self.voices = []          # список (id, имя) доступных голосов
        self.engine = None
        self.generation = 0       # номер «поколения»: при остановке увеличивается
        self.current_gen = 0
        threading.Thread(target=self._run, daemon=True).start()

    # ----- методы, которые вызывает окно -----
    def stop(self):
        """Прерывает текущую речь и очищает очередь."""
        self.generation += 1
        while not self.jobs.empty():
            try:
                self.jobs.get_nowait()
            except queue.Empty:
                break

    def say(self, text, interrupt=True):
        if interrupt:
            self.stop()
        self.jobs.put(("say", self.generation, text))

    def narrate(self, slides, start):
        self.stop()
        self.jobs.put(("narrate", self.generation, slides, start))

    def save(self, slides, path):
        self.stop()
        self.jobs.put(("save", self.generation, slides, path))

    # ----- внутренняя работа потока -----
    def _cancelled(self):
        return self.current_gen != self.generation

    def _on_word(self, name, location, length):
        # Вызывается движком на каждом слове: так речь можно оборвать на полуслове
        if self._cancelled():
            self.engine.stop()

    def _apply_settings(self):
        e = self.engine
        e.setProperty("rate", int(self.settings["rate"]))
        e.setProperty("volume", self.settings["volume"] / 100)
        if self.settings["voice_id"]:
            try:
                e.setProperty("voice", self.settings["voice_id"])
            except Exception:
                pass

    def _sleep(self, seconds):
        """Пауза, которую можно прервать кнопкой «Стоп»."""
        end = time.time() + seconds
        while time.time() < end:
            if self._cancelled():
                return False
            time.sleep(0.05)
        return True

    def _speak(self, text, sentence_pause=True):
        """Произносит текст по предложениям. False — если прервали."""
        self._apply_settings()
        for sentence in split_sentences(text):
            if self._cancelled():
                return False
            self.engine.say(sentence)
            self.engine.runAndWait()
            if self._cancelled():
                return False
            if sentence_pause and not self._sleep(self.settings["sentence_pause"]):
                return False
        return True

    def _run(self):
        # В Windows фоновому потоку нужно включить COM, иначе голос не заработает
        try:
            import pythoncom
            pythoncom.CoInitialize()
        except Exception:
            pass
        try:
            import pyttsx3
            self.engine = pyttsx3.init()
            self.engine.connect("started-word", self._on_word)
            self.voices = [(v.id, v.name) for v in self.engine.getProperty("voices")]
        except Exception as err:
            self.ui.put(("error", f"Синтезатор речи не запустился: {err}"))
            return

        while True:
            job = self.jobs.get()
            kind, gen = job[0], job[1]
            if gen != self.generation:
                continue                       # задание уже отменено
            self.current_gen = gen
            try:
                if kind == "say":
                    self._speak(job[2], sentence_pause=False)
                elif kind == "narrate":
                    self._narrate(job[2], job[3])
                elif kind == "save":
                    self._save(job[2], job[3])
            except Exception as err:
                self.ui.put(("error", f"Ошибка озвучивания: {err}"))
                self.ui.put(("narration_end", False))

    def _narrate(self, slides, start):
        # Если озвучку прервали (Стоп или переход на другой слайд), просто выходим:
        # окно уже знает об этом, а новое задание может уже ждать в очереди.
        for i in range(start, len(slides)):
            if self._cancelled():
                return
            self.ui.put(("slide", i))
            if not self._speak(slide_to_speech(slides, i, self.settings)):
                return
            if i < len(slides) - 1:
                self.ui.put(("status", f"Пауза {self.settings['slide_pause']:g} с перед следующим слайдом"))
                if not self._sleep(self.settings["slide_pause"]):
                    return
        self.ui.put(("narration_end", True))

    def _save(self, slides, out_path):
        self._apply_settings()
        tmp = Path(tempfile.mkdtemp(prefix="slidevoice_"))
        files = []
        for i in range(len(slides)):
            if self._cancelled():
                self.ui.put(("status", "Сохранение отменено"))
                return
            self.ui.put(("save_progress", i + 1, len(slides)))
            f = tmp / f"slide_{i + 1:03d}.wav"
            self.engine.save_to_file(slide_to_speech(slides, i, self.settings), str(f))
            self.engine.runAndWait()
            files.append(f)

        timings = merge_wavs(files, self.settings["slide_pause"], out_path)

        # Рядом с аудио сохраняем текстовый файл: когда начинается каждый слайд
        timing_path = Path(out_path).with_suffix(".txt")
        with open(timing_path, "w", encoding="utf-8") as t:
            for i, sec in enumerate(timings):
                title = slides[i]["title"] or "без заголовка"
                t.write(f"{format_time(sec)}  Слайд {i + 1}: {title}\n")
        for f in files:
            try:
                f.unlink()
            except OSError:
                pass
        self.ui.put(("saved", str(out_path)))




# ---------------------------------------------------------------------------
#  ВСПОМОГАТЕЛЬНОЕ ДЛЯ РИСОВАНИЯ
# ---------------------------------------------------------------------------
def mix(color1, color2, t):
    """Смешивает два цвета: t=0 — первый, t=1 — второй. Нужно для плавной подсветки."""
    a = [int(color1[i:i + 2], 16) for i in (1, 3, 5)]
    b = [int(color2[i:i + 2], 16) for i in (1, 3, 5)]
    return "#" + "".join(f"{round(x + (y - x) * t):02x}" for x, y in zip(a, b))


def rounded_rect_points(x1, y1, x2, y2, r):
    """Точки прямоугольника со скруглёнными углами (каждый угол — дуга из 8 отрезков)."""
    r = max(0, min(r, (x2 - x1) / 2, (y2 - y1) / 2))
    corners = [(x2 - r, y1 + r, -90), (x2 - r, y2 - r, 0),
               (x1 + r, y2 - r, 90), (x1 + r, y1 + r, 180)]
    points = []
    for cx, cy, start in corners:
        for k in range(9):
            angle = math.radians(start + k * 90 / 8)
            points += [cx + r * math.cos(angle), cy + r * math.sin(angle)]
    return points


def ease_out(t):
    """Плавное замедление в конце анимации."""
    return 1 - (1 - t) ** 3


def work_area():
    """Размер экрана без панели задач Windows: (x, y, ширина, высота)."""
    if sys.platform == "win32":
        try:
            import ctypes
            from ctypes import wintypes
            rect = wintypes.RECT()
            ctypes.windll.user32.SystemParametersInfoW(0x30, 0, ctypes.byref(rect), 0)
            return rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top
        except Exception:
            pass
    return None


# ---------------------------------------------------------------------------
#  СВОИ ЭЛЕМЕНТЫ ИНТЕРФЕЙСА
# ---------------------------------------------------------------------------
class Card(tk.Canvas):
    """Карточка со скруглёнными углами. Элементы кладутся в card.body."""

    def __init__(self, parent, width=None, radius=24, pad=22, outline=DIM):
        super().__init__(parent, bg=parent.cget("bg"), highlightthickness=0, bd=0,
                         height=60, **({"width": width} if width else {}))
        self.radius, self.pad, self.outline = radius, pad, outline
        self.body = tk.Frame(self, bg=SURFACE)
        self._window = self.create_window(pad, pad, window=self.body, anchor="nw")
        self.bind("<Configure>", self._redraw)
        self.body.bind("<Configure>", self._fit_height)

    def _fit_height(self, _=None):
        need = self.body.winfo_reqheight() + 2 * self.pad
        if int(float(self.cget("height"))) != need:
            self.config(height=need)

    def _redraw(self, _=None):
        w, h = self.winfo_width(), self.winfo_height()
        self.delete("shape")
        self.create_polygon(rounded_rect_points(2, 2, w - 2, h - 2, self.radius),
                            fill=SURFACE, outline=self.outline, width=2, tags="shape")
        self.tag_lower("shape")
        self.itemconfigure(self._window, width=max(1, w - 2 * self.pad))


class RoundButton(tk.Canvas):
    """Большая круглая кнопка: плавно светлеет при наведении, нажимается мышью,
    Enter или Пробелом, в фокусе обводится белым кольцом."""

    def __init__(self, parent, app, text, command, size=220, hint=None, font_size=20):
        super().__init__(parent, width=size, height=size, bg=parent.cget("bg"),
                         highlightthickness=0, bd=0, takefocus=1, cursor="hand2")
        self.app, self.text, self.command, self.size = app, text, command, size
        self.font_size = font_size
        self.hint = hint or f"Кнопка. {text.replace(chr(10), ' ')}"
        self.glow = 0.0          # 0 — обычный цвет, 1 — цвет при наведении
        self.glow_target = 0.0
        self.pressed = False
        self.focused = False
        self._anim = None

        self.bind("<Enter>", lambda e: (self._hover(True), app.announce(self.hint)))
        self.bind("<Leave>", lambda e: (self._hover(False), self._set_pressed(False)))
        self.bind("<ButtonPress-1>", lambda e: (self.focus_set(), self._set_pressed(True)))
        self.bind("<ButtonRelease-1>", self._release)
        self.bind("<Return>", self._key_press)
        self.bind("<space>", self._key_press)
        self.bind("<FocusIn>", lambda e: (setattr(self, "focused", True), self.draw(),
                                          app.scroll_into_view(self), app.announce(self.hint)))
        self.bind("<FocusOut>", lambda e: (setattr(self, "focused", False), self.draw()))
        self.draw()

    def _hover(self, on):
        self.glow_target = 1.0 if on else 0.0
        if self._anim is None:
            self._animate()

    def _animate(self):
        self.glow += (self.glow_target - self.glow) * 0.3
        if abs(self.glow - self.glow_target) < 0.02:
            self.glow = self.glow_target
        self.draw()
        self._anim = None if self.glow == self.glow_target else self.after(16, self._animate)

    def _set_pressed(self, value):
        self.pressed = value
        self.draw()

    def _release(self, event):
        inside = 0 <= event.x <= self.size and 0 <= event.y <= self.size
        was = self.pressed
        self._set_pressed(False)
        if was and inside:
            self.after(30, self.command)

    def _key_press(self, _=None):
        self._set_pressed(True)
        self.after(90, lambda: (self._set_pressed(False), self.command()))
        return "break"

    def draw(self):
        self.delete("all")
        s = self.size
        shift = 4 if self.pressed else 0
        color = YELLOW_DOWN if self.pressed else mix(YELLOW, YELLOW_HOVER, self.glow)
        if self.focused:                                        # белое кольцо фокуса
            self.create_oval(2, 2, s - 2, s - 2, outline=WHITE, width=5)
        self.create_oval(16, 19, s - 9, s - 6, fill="#2A2400", outline="")   # тень
        self.create_oval(12 + shift, 12 + shift, s - 12 + shift, s - 12 + shift,
                         fill=color, outline="#101010", width=3)
        self.create_text(s / 2 + shift, s / 2 + shift, text=self.text, justify="center",
                         fill=BLACK, width=s - 40,
                         font=(FONT, int(self.font_size * self.app.scale), "bold"))


class Slider(tk.Canvas):
    """Ползунок: жёлтая заполненная дорожка, круглая ручка, значение справа.
    Управляется мышью и стрелками (Home/End — минимум/максимум)."""

    def __init__(self, parent, app, caption, frm, to, step, value, unit, on_change):
        h = int(64 * app.scale)
        super().__init__(parent, height=h, bg=parent.cget("bg"), highlightthickness=0,
                         bd=0, takefocus=1, cursor="hand2")
        self.app, self.caption, self.unit = app, caption, unit
        self.frm, self.to, self.step = frm, to, step
        self.value = value
        self.on_change = on_change
        self.focused = False
        self._say_job = None

        self.bind("<Configure>", lambda e: self.draw())
        for key, delta in (("<Left>", -1), ("<Down>", -1), ("<Right>", 1), ("<Up>", 1)):
            self.bind(key, lambda e, d=delta: (self.set(self.value + d * self.step), "break")[1])
        self.bind("<Home>", lambda e: self.set(self.frm))
        self.bind("<End>", lambda e: self.set(self.to))
        self.bind("<Button-1>", self._mouse)
        self.bind("<B1-Motion>", self._mouse)
        self.bind("<FocusIn>", lambda e: (setattr(self, "focused", True), self.draw(),
                                          app.scroll_into_view(self),
                                          app.announce(f"Ползунок. {caption}. Сейчас {self.text()}. "
                                                       f"Меняйте стрелками влево и вправо.")))
        self.bind("<FocusOut>", lambda e: (setattr(self, "focused", False), self.draw()))

    def text(self):
        v = self.value
        shown = f"{v:g}" if isinstance(v, float) else str(v)
        return f"{shown} {self.unit}".strip()

    def _geometry(self):
        w, h = self.winfo_width(), self.winfo_height()
        return 22, max(60, w - int(170 * self.app.scale)), h / 2

    def _mouse(self, event):
        self.focus_set()
        x0, x1, _ = self._geometry()
        part = min(1, max(0, (event.x - x0) / (x1 - x0)))
        self.set(self.frm + part * (self.to - self.frm))

    def set(self, v):
        v = round(round((v - self.frm) / self.step) * self.step + self.frm, 2)
        v = min(self.to, max(self.frm, v))
        if self.step >= 1:
            v = int(v)
        if v == self.value:
            return
        self.value = v
        self.on_change(v)
        self.draw()
        # Значение проговаривается, когда пользователь перестал двигать ползунок
        if self._say_job:
            self.after_cancel(self._say_job)
        self._say_job = self.after(350, lambda: self.app.announce(self.text()))

    def draw(self):
        self.delete("all")
        x0, x1, y = self._geometry()
        part = (self.value - self.frm) / (self.to - self.frm)
        xv = x0 + part * (x1 - x0)
        self.create_line(x0, y, x1, y, fill=TRACK, width=12, capstyle="round")
        self.create_line(x0, y, xv, y, fill=YELLOW, width=12, capstyle="round")
        r = 17 * self.app.scale
        if self.focused:
            self.create_oval(xv - r - 7, y - r - 7, xv + r + 7, y + r + 7, outline=WHITE, width=4)
        self.create_oval(xv - r, y - r, xv + r, y + r, fill=YELLOW, outline=BLACK, width=2)
        self.create_text(x1 + 30, y, text=self.text(), anchor="w", fill=WHITE,
                         font=(FONT, int(20 * self.app.scale), "bold"))


class ProgressBar(tk.Canvas):
    """Полоса прогресса со скруглёнными краями."""

    def __init__(self, parent):
        super().__init__(parent, height=22, bg=parent.cget("bg"), highlightthickness=0, bd=0)
        self.part = 0.0
        self.bind("<Configure>", lambda e: self.draw())

    def set(self, part):
        self.part = min(1.0, max(0.0, part))
        self.draw()

    def draw(self):
        self.delete("all")
        w = self.winfo_width()
        self.create_line(11, 11, w - 11, 11, fill=TRACK, width=16, capstyle="round")
        if self.part > 0:
            self.create_line(11, 11, 11 + (w - 22) * self.part, 11, fill=YELLOW,
                             width=16, capstyle="round")


# ---------------------------------------------------------------------------
#  ОКНО ПРИЛОЖЕНИЯ
# ---------------------------------------------------------------------------
class SlideVoiceApp:
    def __init__(self, root):
        self.root = root
        self.store = UserStore()
        self.ui_queue = queue.Queue()
        self.speaker = Speaker(self.ui_queue)

        self.user = None
        self.settings = dict(DEFAULT_SETTINGS)
        self.slides = []
        self.pptx_path = None
        self.current = 0
        self.narrating = False
        self.help_text = ""
        self.screen_keys = []
        self.canvas = None
        self.msg_label = None
        self.status_label = None
        self.progress = None
        self.listbox = None
        self.maximized = False
        self.normal_geometry = "1200x860+80+40"

        self.build_window()
        root.bind_all("<F1>", lambda e: self.speak_help())
        root.bind_all("<MouseWheel>", self._wheel)
        root.bind_all("<Alt-F4>", lambda e: self.quit())
        root.after(100, self.poll_queue)
        self.show_splash()

    @property
    def scale(self):
        return self.settings["font_scale"]

    def font(self, size, bold=False):
        return (FONT, int(size * self.scale), "bold" if bold else "normal")

    # ===== Окно со своей верхней панелью =================================
    def build_window(self):
        root = self.root
        root.title(APP_NAME)
        root.configure(bg=YELLOW)                 # жёлтая рамка вокруг окна
        root.overrideredirect(True)               # убираем стандартную белую рамку Windows

        style = ttk.Style(root)
        try:
            style.theme_use("clam")
        except tk.TclError:
            pass
        style.configure("SV.Vertical.TScrollbar", background=YELLOW, troughcolor=BLACK,
                        bordercolor=BLACK, arrowcolor=BLACK, lightcolor=YELLOW,
                        darkcolor=YELLOW, gripcount=0, arrowsize=20)
        style.map("SV.Vertical.TScrollbar", background=[("active", YELLOW_HOVER)])

        shell = tk.Frame(root, bg=YELLOW, padx=3, pady=3)
        shell.pack(fill="both", expand=True)

        bar = tk.Frame(shell, bg=BAR, height=52)
        bar.pack(fill="x")
        bar.pack_propagate(False)
        dot = tk.Canvas(bar, width=18, height=52, bg=BAR, highlightthickness=0)
        dot.pack(side="left", padx=(18, 0))
        dot.create_oval(4, 21, 14, 31, fill=YELLOW, outline="")
        name = tk.Label(bar, text=APP_NAME, bg=BAR, fg=YELLOW, font=(FONT, 16, "bold"))
        name.pack(side="left", padx=(8, 0))

        for glyph, cmd, hover in (("×", self.quit, "#B3261E"),
                                  ("□", self.toggle_maximize, "#222222"),
                                  ("—", self.minimize, "#222222")):
            b = tk.Button(bar, text=glyph, command=cmd, bg=BAR, fg=YELLOW, bd=0,
                          relief="flat", activebackground=hover, activeforeground=YELLOW,
                          font=(FONT, 16, "bold"), width=4, cursor="hand2", takefocus=0)
            b.pack(side="right", fill="y")
            b.bind("<Enter>", lambda e, w=b, c=hover: w.config(bg=c))
            b.bind("<Leave>", lambda e, w=b: w.config(bg=BAR))

        # Окно можно двигать за верхнюю панель, двойной щелчок — развернуть
        for w in (bar, dot, name):
            w.bind("<ButtonPress-1>", self._drag_start)
            w.bind("<B1-Motion>", self._drag_move)
            w.bind("<Double-Button-1>", lambda e: self.toggle_maximize())

        tk.Frame(shell, bg="#3A3100", height=1).pack(fill="x")
        self.container = tk.Frame(shell, bg=BLACK)
        self.container.pack(fill="both", expand=True)

        grip = tk.Label(shell, text="◢", bg=BLACK, fg=YELLOW, font=(FONT, 12),
                        cursor="size_nw_se")
        grip.place(relx=1, rely=1, anchor="se")
        grip.bind("<ButtonPress-1>", self._resize_start)
        grip.bind("<B1-Motion>", self._resize_move)
        self.grip = grip

        root.geometry(self.normal_geometry)
        self.toggle_maximize()                    # для слабовидящих сразу во весь экран
        root.after(30, self._show_in_taskbar)

    def _show_in_taskbar(self):
        """Окно без рамки Windows по умолчанию прячет из панели задач — возвращаем его туда."""
        if sys.platform == "win32":
            try:
                import ctypes
                user32 = ctypes.windll.user32
                hwnd = user32.GetParent(self.root.winfo_id())
                ex = user32.GetWindowLongW(hwnd, -20)                 # GWL_EXSTYLE
                ex = (ex & ~0x00000080) | 0x00040000                  # не TOOLWINDOW, а APPWINDOW
                user32.SetWindowLongW(hwnd, -20, ex)
                self.root.withdraw()
                self.root.after(20, self.root.deiconify)
            except Exception:
                pass
        self.root.after(80, self.root.focus_force)

    def minimize(self):
        if sys.platform == "win32":
            try:
                import ctypes
                hwnd = ctypes.windll.user32.GetParent(self.root.winfo_id())
                ctypes.windll.user32.ShowWindow(hwnd, 6)              # SW_MINIMIZE
                return
            except Exception:
                pass
        self.root.overrideredirect(False)
        self.root.iconify()

    def toggle_maximize(self):
        if self.maximized:
            self.root.geometry(self.normal_geometry)
            self.maximized = False
        else:
            if self.root.winfo_ismapped():         # запоминаем размер, чтобы потом вернуть
                self.normal_geometry = self.root.geometry()
            area = work_area()
            if area:
                x, y, w, h = area
            else:
                x, y = 0, 0
                w, h = self.root.winfo_screenwidth(), self.root.winfo_screenheight()
            self.root.geometry(f"{w}x{h}+{x}+{y}")
            self.maximized = True

    def _drag_start(self, e):
        self._drag = (e.x_root - self.root.winfo_x(), e.y_root - self.root.winfo_y())

    def _drag_move(self, e):
        if self.maximized:          # тянем развёрнутое окно — сначала возвращаем обычный размер
            self.toggle_maximize()
            self._drag = (self.root.winfo_width() // 2, 26)
        self.root.geometry(f"+{e.x_root - self._drag[0]}+{e.y_root - self._drag[1]}")

    def _resize_start(self, e):
        self._resize = (e.x_root, e.y_root, self.root.winfo_width(), self.root.winfo_height())

    def _resize_move(self, e):
        x, y, w, h = self._resize
        self.maximized = False
        self.root.geometry(f"{max(820, w + e.x_root - x)}x{max(600, h + e.y_root - y)}")

    # ===== Голос и сообщения ==============================================
    def announce(self, text, force=False):
        """Проговаривает подсказку (если подсказки включены и не идёт озвучивание)."""
        if self.narrating:
            return
        if force or self.settings["hints"]:
            self.speaker.say(text)

    def message(self, text, error=False):
        """Крупное сообщение на экране + голосом."""
        if self.msg_label is not None and self.msg_label.winfo_exists():
            self.msg_label.config(text=("⚠  " if error else "✓  ") + text,
                                  fg=RED if error else YELLOW)
        self.announce(text, force=True)

    def speak_help(self):
        if self.help_text:
            self.announce(self.help_text, force=True)

    def set_status(self, text):
        if self.status_label is not None and self.status_label.winfo_exists():
            self.status_label.config(text=text)

    def set_progress(self, part):
        if self.progress is not None and self.progress.winfo_exists():
            self.progress.set(part)

    # ===== Сообщения из потока речи ======================================
    def poll_queue(self):
        try:
            while True:
                msg = self.ui_queue.get_nowait()
                kind = msg[0]
                if kind == "slide":
                    i = msg[1]
                    self.select_slide(i, speak=False)
                    if self.slides:
                        self.set_status(f"Читаю слайд {i + 1} из {len(self.slides)}")
                        self.set_progress((i + 1) / len(self.slides))
                elif kind == "save_progress":
                    self.set_status(f"Записываю слайд {msg[1]} из {msg[2]}…")
                    self.set_progress((msg[1] - 1) / msg[2])
                elif kind == "status":
                    self.set_status(msg[1])
                elif kind == "narration_end":
                    was_playing = self.narrating      # пример в настройках сюда не попадает
                    self.narrating = False
                    if msg[1] and was_playing:
                        self.set_status("Презентация озвучена полностью")
                        self.announce("Презентация озвучена полностью.", force=True)
                elif kind == "saved":
                    self.narrating = False
                    self.set_progress(1)
                    self.set_status(f"Аудио сохранено: {Path(msg[1]).name}")
                    self.message(f"Готово. Аудио сохранено в файл {Path(msg[1]).name}. "
                                 f"Рядом лежит файл с временем начала каждого слайда.")
                elif kind == "error":
                    self.narrating = False
                    self.set_status(msg[1])
                    self.message(msg[1], error=True)
        except queue.Empty:
            pass
        self.root.after(100, self.poll_queue)

    # ===== Экраны и прокрутка ============================================
    def clear(self):
        for seq in self.screen_keys:
            self.root.unbind(seq)
        self.screen_keys = []
        self.canvas = None
        self.msg_label = self.status_label = self.progress = self.listbox = None
        for w in self.container.winfo_children():
            w.destroy()

    def bind_key(self, seq, func):
        self.root.bind(seq, lambda e: (func(), "break")[1])
        self.screen_keys.append(seq)

    def page(self):
        """Прокручиваемая страница на всю ширину окна. Возвращает рамку для содержимого."""
        canvas = tk.Canvas(self.container, bg=BLACK, highlightthickness=0, bd=0,
                           yscrollincrement=30)
        bar = ttk.Scrollbar(self.container, orient="vertical", command=canvas.yview,
                            style="SV.Vertical.TScrollbar")
        inner = tk.Frame(canvas, bg=BLACK, padx=34, pady=26)
        win = canvas.create_window(0, 0, window=inner, anchor="nw")
        inner.bind("<Configure>", lambda e: canvas.configure(scrollregion=canvas.bbox("all")))
        canvas.bind("<Configure>", lambda e: canvas.itemconfigure(win, width=e.width))
        canvas.configure(yscrollcommand=bar.set)
        bar.pack(side="right", fill="y")
        canvas.pack(side="left", fill="both", expand=True)
        self.canvas, self.inner = canvas, inner
        self.grip.lift()
        return inner

    def _wheel(self, e):
        if not self.canvas or not self.canvas.winfo_exists():
            return
        if isinstance(e.widget, (tk.Listbox, tk.Text)):
            return                                   # у списка и текста своя прокрутка
        self.canvas.yview_scroll(-1 if e.delta > 0 else 1, "units")

    def scroll_into_view(self, widget):
        """При переходе Tab-ом прокручивает страницу к элементу в фокусе."""
        if not self.canvas or not self.canvas.winfo_exists():
            return
        try:
            y = widget.winfo_rooty() - self.inner.winfo_rooty()
            total = max(self.inner.winfo_height(), 1)
            top = self.canvas.canvasy(0)
            view = self.canvas.winfo_height()
            if y < top or y + widget.winfo_height() > top + view:
                self.canvas.yview_moveto(max(0, (y - 80) / total))
        except tk.TclError:
            pass

    # ===== Готовые элементы ==============================================
    def label(self, parent, text, size=17, bold=False, fg=WHITE, **kw):
        return tk.Label(parent, text=text, font=self.font(size, bold), bg=parent.cget("bg"),
                        fg=fg, justify="left", **kw)

    def button(self, parent, text, command, kind="primary", size=17, hint=None):
        """kind="primary" — жёлтая кнопка, "secondary" — тёмная с жёлтым текстом."""
        if kind == "primary":
            bg, fg, over = YELLOW, BLACK, YELLOW_HOVER
        else:
            bg, fg, over = "#1A1A1A", YELLOW, "#2A2A2A"
        b = tk.Button(parent, text=text, command=command, font=self.font(size, True),
                      bg=bg, fg=fg, activebackground=WHITE, activeforeground=BLACK,
                      relief="flat", bd=0, padx=20, pady=10, cursor="hand2",
                      highlightthickness=0, takefocus=1)
        say = hint or (lambda: f"Кнопка. {b.cget('text')}")
        state = {"focus": False}

        def paint(hover=False):
            if state["focus"]:
                b.config(bg=WHITE, fg=BLACK)        # в фокусе кнопка становится белой
            else:
                b.config(bg=over if hover else bg, fg=fg)

        def on_focus(_):
            state["focus"] = True
            paint()
            self.scroll_into_view(b)
            self.announce(say() if callable(say) else say)

        b.bind("<FocusIn>", on_focus)
        b.bind("<FocusOut>", lambda e: (state.update(focus=False), paint()))
        b.bind("<Enter>", lambda e: (paint(True), self.announce(say() if callable(say) else say)))
        b.bind("<Leave>", lambda e: paint())
        b.bind("<Return>", lambda e: command())
        return b

    def entry(self, parent, caption, secret=False, value=""):
        """Подпись + поле ввода с жёлтой рамкой (в фокусе рамка белая)."""
        self.label(parent, caption, 17, True).pack(anchor="w", pady=(14, 6))
        e = tk.Entry(parent, font=self.font(19), bg=FIELD, fg=WHITE, insertbackground=YELLOW,
                     insertwidth=3, relief="flat", show="●" if secret else "",
                     highlightthickness=3, highlightbackground=YELLOW, highlightcolor=WHITE)
        e.insert(0, value)
        e.pack(fill="x", ipady=9)
        hint = f"Поле ввода. {caption}" + (". Пароль" if secret else "")
        e.bind("<FocusIn>", lambda ev: (self.scroll_into_view(e), self.announce(hint)))
        return e

    def card(self, parent, title=None, description=None, width=None):
        """Карточка с заголовком и пояснением. Возвращает рамку для содержимого."""
        c = Card(parent, width=width)
        if title:
            self.label(c.body, title, 22, True).pack(anchor="w")
        if description:
            d = self.label(c.body, description, 15, fg=MUTED)
            d.pack(anchor="w", fill="x", pady=(4, 10))
            d.bind("<Configure>", lambda e: d.config(wraplength=max(200, e.width - 10)))
        return c

    def message_line(self, parent):
        self.msg_label = self.label(parent, "", 17, True, fg=YELLOW)
        self.msg_label.pack(anchor="w", fill="x", pady=(12, 0))
        self.msg_label.bind("<Configure>",
                            lambda e: self.msg_label.config(wraplength=max(200, e.width - 10)))

    def header(self, parent, title, subtitle):
        top = tk.Frame(parent, bg=BLACK)
        top.pack(fill="x", pady=(0, 20))
        right = tk.Frame(top, bg=BLACK)
        right.pack(side="right", anchor="n")
        self.label(top, title, 32, True, fg=YELLOW).pack(anchor="w")
        self.label(top, subtitle, 15, fg=MUTED).pack(anchor="w", pady=(4, 0))
        return right

    def add_show_password(self, parent, fields):
        state = {"shown": False}

        def toggle():
            state["shown"] = not state["shown"]
            for f in fields:
                f.config(show="" if state["shown"] else "●")
            b.config(text="◎  Скрыть пароль" if state["shown"] else "◉  Показать пароль")
            self.announce("Пароль показан" if state["shown"] else "Пароль скрыт", force=True)

        b = self.button(parent, "◉  Показать пароль", toggle, kind="secondary", size=14)
        return b

    # ======================================================================
    #  ЭКРАН 1: ЗАСТАВКА
    # ======================================================================
    def show_splash(self):
        self.clear()
        self.help_text = "Заставка. Нажмите любую клавишу, чтобы продолжить."
        stage = tk.Frame(self.container, bg=BLACK)
        stage.pack(fill="both", expand=True)
        logo = tk.Label(stage, text="", bg=BLACK, fg=YELLOW, font=(FONT, 76, "bold"))
        logo.place(relx=0.5, rely=0.45, anchor="center")
        sub = tk.Label(stage, text="", bg=BLACK, fg=MUTED, font=(FONT, 24))
        sub.place(relx=0.5, rely=0.58, anchor="center")
        self.speaker.say("СлайдВойс. Озвучивание презентаций.")
        state = {"done": False}

        def finish(_=None):
            if not state["done"]:
                state["done"] = True
                self.root.unbind("<Key>")
                self.show_auth("login", animate=True)

        def type_letter(i=0):
            if state["done"] or not logo.winfo_exists():
                return
            logo.config(text=APP_NAME[:i])
            if i < len(APP_NAME):
                self.root.after(85, type_letter, i + 1)
            else:
                sub.config(text="Озвучивание презентаций")
                self.root.after(1000, fly, 0)

        def fly(step):
            """Логотип уменьшается и улетает в левый верхний угол."""
            if state["done"] or not logo.winfo_exists():
                return
            sub.place_forget()
            t = ease_out(step / 18)
            logo.config(font=(FONT, int(76 + (32 - 76) * t), "bold"))
            w, h = stage.winfo_width(), stage.winfo_height()
            lw, lh = logo.winfo_reqwidth(), logo.winfo_reqheight()
            sx, sy = w / 2, h * 0.45                       # откуда (центр экрана)
            tx, ty = 34 + lw / 2, 26 + lh / 2              # куда (левый верхний угол)
            logo.place(x=sx + (tx - sx) * t, y=sy + (ty - sy) * t, relx=0, rely=0,
                       anchor="center")
            if step < 18:
                self.root.after(16, fly, step + 1)
            else:
                finish()

        self.root.bind("<Key>", finish)
        type_letter()

    # ======================================================================
    #  ЭКРАН 2: ВХОД И РЕГИСТРАЦИЯ
    # ======================================================================
    def show_auth(self, mode="login", animate=False):
        self.clear()
        page = self.page()
        tk.Label(page, text=APP_NAME, bg=BLACK, fg=YELLOW,
                 font=(FONT, 32, "bold")).pack(anchor="w")
        card = self.card(page, width=int(620 * self.scale))
        top_gap = 170 if animate else 30
        card.pack(pady=(top_gap, 30))
        body = card.body
        register = mode == "register"

        self.label(body, "Регистрация" if register else "Вход в SlideVoice", 28, True,
                   fg=YELLOW).pack(anchor="w", pady=(0, 4))
        self.label(body, "Заполните поля и нажмите «Создать профиль»" if register else
                   "Введите логин и пароль", 15, fg=MUTED).pack(anchor="w")

        if register:
            self.help_text = ("Экран регистрации. Заполните имя, логин, электронную почту "
                              "и дважды введите пароль, затем нажмите Создать профиль. "
                              "Переход между полями — клавиша Tab.")
            name = self.entry(body, "Имя")
            login = self.entry(body, "Логин (не короче 3 символов)")
            email = self.entry(body, "Электронная почта")
            pwd = self.entry(body, "Пароль (не короче 6 символов)", secret=True)
            pwd2 = self.entry(body, "Повторите пароль", secret=True)
            first, fields = name, [pwd, pwd2]

            def submit():
                err = self.store.register(name.get(), login.get(), email.get(),
                                          pwd.get(), pwd2.get())
                if err:
                    self.message(err, error=True)
                else:
                    self.show_auth("login")
                    self.message("Профиль создан. Теперь войдите.")

            pwd2.bind("<Return>", lambda e: submit())
            main_text, switch_text = "СОЗДАТЬ ПРОФИЛЬ", "Уже есть профиль? Войти"
            switch_to = "login"
        else:
            self.help_text = ("Экран входа. Введите логин и пароль и нажмите Войти. "
                              "Если у вас нет профиля, нажмите Создать профиль. "
                              "Переход между полями — клавиша Tab.")
            login = self.entry(body, "Логин")
            pwd = self.entry(body, "Пароль", secret=True)
            first, fields = login, [pwd]

            def submit():
                if self.store.check(login.get(), pwd.get()):
                    self.login(login.get().strip().lower())
                else:
                    self.message("Неверный логин или пароль. Попробуйте ещё раз.", error=True)
                    pwd.delete(0, "end")
                    pwd.focus_set()

            login.bind("<Return>", lambda e: pwd.focus_set())
            pwd.bind("<Return>", lambda e: submit())
            main_text, switch_text = "ВОЙТИ", "Создать профиль"
            switch_to = "register"

        self.add_show_password(body, fields).pack(anchor="w", pady=(12, 0))
        self.message_line(body)
        self.button(body, main_text, submit, size=19).pack(fill="x", pady=(16, 10), ipady=4)
        self.button(body, switch_text, lambda: self.show_auth(switch_to),
                    kind="secondary", size=16).pack(fill="x")

        first.focus_set()
        self.announce(("Регистрация. Введите имя." if register else
                       "Вход в СлайдВойс. Введите логин.") + " Для справки нажмите F1.",
                      force=True)

        if animate:                               # карточка плавно выезжает снизу
            def slide(step=0):
                if not card.winfo_exists():
                    return
                gap = 170 + (30 - 170) * ease_out(step / 22)
                card.pack_configure(pady=(int(gap), 30))
                if step < 22:
                    self.root.after(16, slide, step + 1)
            slide()

    def login(self, user):
        self.user = user
        self.settings = self.store.users[user]["settings"]
        for k, v in DEFAULT_SETTINGS.items():     # на случай старых профилей
            self.settings.setdefault(k, v)
        self.speaker.settings = self.settings
        self.show_main(greeting=f"Здравствуйте, {self.store.users[user]['name']}!")

    # ======================================================================
    #  ЭКРАН 3: ГЛАВНЫЙ — ОЗВУЧИВАНИЕ
    # ======================================================================
    def show_main(self, greeting=None):
        self.clear()
        self.help_text = ("Главный экран. Клавиши: Ctrl O — открыть презентацию. "
                          "F5 — озвучить с выбранного слайда. Escape — остановить. "
                          "Page Down — следующий слайд, Page Up — предыдущий. "
                          "Ctrl S — сохранить озвучку в файл. F2 — настройки озвучки. "
                          "F3 — профиль. F1 — эта справка.")
        page = self.page()
        right = self.header(page, APP_NAME, "Озвучивание презентаций PowerPoint для слабовидящих")
        name = self.store.users[self.user]["name"]
        self.button(right, "Выйти", self.logout, kind="secondary", size=14).pack(side="right", padx=(8, 0))
        self.button(right, f"Профиль: {name}  (F3)", self.show_profile,
                    kind="secondary", size=14).pack(side="right", padx=8)
        self.button(right, "Настройки  (F2)", self.show_settings, size=14).pack(side="right", padx=8)

        # --- 01 Презентация ---
        c1 = self.card(page, "01   Презентация",
                       "Откройте файл PowerPoint (.pptx). Слева список слайдов, справа текст "
                       "выбранного слайда. Горячая клавиша — Ctrl+O.")
        c1.pack(fill="x", pady=(0, 18))
        row = tk.Frame(c1.body, bg=SURFACE)
        row.pack(fill="x", pady=(0, 12))
        b_open = self.button(row, "Открыть презентацию", self.open_file, size=16)
        b_open.pack(side="left")
        self.file_label = self.label(row, "Файл не выбран", 16, fg=MUTED)
        self.file_label.pack(side="left", padx=16)

        cols = tk.Frame(c1.body, bg=SURFACE)
        cols.pack(fill="x")
        cols.columnconfigure(0, weight=1, uniform="c")
        cols.columnconfigure(1, weight=2, uniform="c")
        self.listbox = tk.Listbox(cols, font=self.font(17), bg=FIELD, fg=WHITE, height=9,
                                  selectbackground=YELLOW, selectforeground=BLACK,
                                  highlightthickness=3, highlightbackground=DIM,
                                  highlightcolor=WHITE, relief="flat", activestyle="none",
                                  exportselection=False)
        self.listbox.grid(row=0, column=0, sticky="nsew")
        self.listbox.bind("<<ListboxSelect>>", self.on_list_select)
        self.listbox.bind("<Return>", lambda e: self.play())
        self.listbox.bind("<FocusIn>", lambda e: (self.scroll_into_view(self.listbox), self.announce(
            "Список слайдов. Стрелками выберите слайд, Enter — озвучить с него."
            if self.slides else "Список слайдов пуст. Откройте презентацию.")))

        self.textbox = tk.Text(cols, font=self.font(18), bg=FIELD, fg=WHITE, wrap="word",
                               height=9, relief="flat", padx=16, pady=12, spacing2=6,
                               highlightthickness=3, highlightbackground=DIM,
                               highlightcolor=WHITE, insertbackground=YELLOW)
        self.textbox.grid(row=0, column=1, sticky="nsew", padx=(16, 0))
        self.textbox.insert("1.0", "Здесь появится текст слайда.")
        self.textbox.config(state="disabled")
        self.textbox.bind("<Tab>", lambda e: (e.widget.tk_focusNext().focus_set(), "break")[1])
        self.textbox.bind("<FocusIn>", lambda e: self.announce(
            "Текст слайда. " + self.textbox.get("1.0", "end").strip()))

        # --- Круглые кнопки управления ---
        actions = tk.Frame(page, bg=BLACK)
        actions.pack(pady=(4, 6))
        RoundButton(actions, self, "◀\nНазад", lambda: self.step(-1), size=140, font_size=15,
                    hint="Кнопка. Предыдущий слайд. Клавиша Page Up").pack(side="left", padx=12)
        RoundButton(actions, self, "■\nСтоп", self.stop, size=160, font_size=16,
                    hint="Кнопка. Остановить озвучивание. Клавиша Escape").pack(side="left", padx=12)
        RoundButton(actions, self, "▶\nОЗВУЧИТЬ", self.play, size=240, font_size=22,
                    hint="Кнопка. Озвучить презентацию с выбранного слайда. Клавиша F5"
                    ).pack(side="left", padx=12)
        RoundButton(actions, self, "⬇\nСохранить", self.save_audio, size=160, font_size=15,
                    hint="Кнопка. Сохранить озвучку в аудиофайл. Ctrl S").pack(side="left", padx=12)
        RoundButton(actions, self, "▶\nВперёд", lambda: self.step(1), size=140, font_size=15,
                    hint="Кнопка. Следующий слайд. Клавиша Page Down").pack(side="left", padx=12)

        # --- 02 Выполнение ---
        c2 = self.card(page, "02   Выполнение", "Здесь видно, какой слайд сейчас читается.")
        c2.pack(fill="x", pady=(18, 18))
        self.progress = ProgressBar(c2.body)
        self.progress.pack(fill="x", pady=(0, 12))
        self.status_label = self.label(c2.body, "Откройте презентацию: Ctrl+O", 19, True, fg=YELLOW)
        self.status_label.pack(anchor="w")
        self.message_line(c2.body)

        self.label(page, "F1 — справка   ·   Ctrl+O — открыть   ·   F5 — озвучить   ·   "
                         "Esc — стоп   ·   PgUp / PgDn — слайды   ·   Ctrl+S — сохранить",
                   14, fg=MUTED).pack(anchor="w")

        for seq, func in (("<Control-o>", self.open_file), ("<Control-O>", self.open_file),
                          ("<Control-s>", self.save_audio), ("<Control-S>", self.save_audio),
                          ("<F5>", self.play), ("<Escape>", self.stop),
                          ("<Next>", lambda: self.step(1)), ("<Prior>", lambda: self.step(-1)),
                          ("<F2>", self.show_settings), ("<F3>", self.show_profile)):
            self.bind_key(seq, func)

        if self.slides:              # вернулись из настроек — та же презентация на месте
            self.fill_slides()
            self.select_slide(self.current, speak=False)

        b_open.focus_set()
        self.announce((greeting + " " if greeting else "") +
                      "Главный экран. Для справки по клавишам нажмите F1.", force=True)

    # ----- работа с презентацией -----
    def open_file(self):
        self.stop()
        path = filedialog.askopenfilename(title="Выберите презентацию",
                                          filetypes=[("Презентации PowerPoint", "*.pptx")])
        if not path:
            return
        try:
            slides = load_presentation(path)
        except Exception as err:
            self.message(f"Не удалось открыть файл: {err}", error=True)
            return
        if not slides:
            self.message("В презентации нет слайдов.", error=True)
            return
        self.slides, self.pptx_path, self.current = slides, path, 0
        self.fill_slides()
        self.select_slide(0, speak=False)
        self.set_progress(0)
        self.set_status(f"Слайдов: {len(slides)}. Нажмите «Озвучить» или F5.")
        self.announce(f"Презентация открыта. Слайдов: {len(slides)}. "
                      f"Нажмите F5, чтобы начать озвучивание.", force=True)
        self.listbox.focus_set()

    def fill_slides(self):
        self.listbox.delete(0, "end")
        for i, s in enumerate(self.slides):
            self.listbox.insert("end", f"  {i + 1}.  {s['title'] or 'Без заголовка'}")
        if self.pptx_path:
            self.file_label.config(text=Path(self.pptx_path).name, fg=WHITE)

    def select_slide(self, index, speak=True):
        if not self.slides or self.listbox is None or not self.listbox.winfo_exists():
            return
        index = max(0, min(index, len(self.slides) - 1))
        self.current = index
        self.listbox.selection_clear(0, "end")
        self.listbox.selection_set(index)
        self.listbox.activate(index)
        self.listbox.see(index)
        s = self.slides[index]
        text = s["title"] + "\n\n" + s["body"]
        if s["notes"]:
            text += "\n\nЗаметки докладчика:\n" + s["notes"]
        self.textbox.config(state="normal")
        self.textbox.delete("1.0", "end")
        self.textbox.insert("1.0", text.strip() or "На этом слайде нет текста.")
        self.textbox.config(state="disabled")
        if speak:
            self.announce(f"Слайд {index + 1}. {s['title'] or 'Без заголовка'}")

    def on_list_select(self, _):
        sel = self.listbox.curselection()
        if sel and sel[0] != self.current:
            self.select_slide(sel[0])

    def step(self, delta):
        if not self.slides:
            self.message("Сначала откройте презентацию.", error=True)
            return
        was_playing = self.narrating
        self.stop()
        self.select_slide(self.current + delta, speak=not was_playing)
        if was_playing:
            self.play()

    def play(self):
        if not self.slides:
            self.message("Сначала откройте презентацию.", error=True)
            return
        self.narrating = True
        self.speaker.narrate(self.slides, self.current)

    def stop(self):
        if self.narrating:
            self.narrating = False
            self.set_status("Озвучивание остановлено")
        self.speaker.stop()

    def save_audio(self):
        if not self.slides:
            self.message("Сначала откройте презентацию.", error=True)
            return
        self.stop()
        path = filedialog.asksaveasfilename(title="Сохранить озвучку", defaultextension=".wav",
                                            initialfile=Path(self.pptx_path).stem + "_озвучка.wav",
                                            filetypes=[("Аудио WAV", "*.wav")])
        if not path:
            return
        self.narrating = True                    # чтобы подсказки не мешали записи
        self.set_progress(0)
        self.speaker.save(self.slides, path)

    def logout(self):
        self.stop()
        self.user = None
        self.slides, self.pptx_path = [], None
        self.settings = dict(DEFAULT_SETTINGS)
        self.speaker.settings = self.settings
        self.show_auth("login")

    # ======================================================================
    #  ЭКРАН 4: НАСТРОЙКИ ОЗВУЧКИ
    # ======================================================================
    def show_settings(self):
        self.stop()
        self.clear()
        self.help_text = ("Настройки озвучки. Переходите между настройками клавишей Tab. "
                          "Ползунки двигаются стрелками влево и вправо. Кнопка Прослушать "
                          "озвучит пример с новыми настройками. Не забудьте нажать Сохранить. "
                          "Escape — назад без сохранения.")
        temp = dict(self.settings)                # меняем копию, пока не нажали «Сохранить»
        page = self.page()
        right = self.header(page, "Настройки озвучки", "Голос, скорость, паузы и внешний вид")

        def back():
            self.speaker.settings = self.settings
            self.show_main()

        def save():
            self.settings.update(temp)
            self.speaker.settings = self.settings
            self.store.save()
            self.show_main()
            self.announce("Настройки сохранены.", force=True)

        def preview():
            sample = [{"title": "Пример озвучки",
                       "body": "Так будет звучать ваша презентация. Между предложениями есть пауза.",
                       "notes": ""}]
            self.speaker.settings = temp
            self.speaker.narrate(sample, 0)

        self.button(right, "Назад  (Esc)", back, kind="secondary", size=14).pack(side="right")

        def slider(parent, caption, key, frm, to, step, unit):
            self.label(parent, caption, 17, True).pack(anchor="w", pady=(10, 0))
            s = Slider(parent, self, caption, frm, to, step, temp[key], unit,
                       lambda v: temp.__setitem__(key, v))
            s.pack(fill="x")
            return s

        def cycle(parent, caption, options, key):
            """Кнопка, которая перебирает варианты по кругу (голос, размер шрифта)."""
            self.label(parent, caption, 17, True).pack(anchor="w", pady=(14, 6))
            values = [o[0] for o in options]
            pos = {"i": values.index(temp[key]) if temp[key] in values else 0}

            def press():
                pos["i"] = (pos["i"] + 1) % len(options)
                temp[key] = options[pos["i"]][0]
                b.config(text="◀ ▶   " + options[pos["i"]][1])
                self.announce(f"{caption}: {options[pos['i']][1]}", force=True)

            b = self.button(parent, "◀ ▶   " + options[pos["i"]][1], press, kind="secondary",
                            size=16, hint=lambda: f"{caption}. Сейчас {options[pos['i']][1]}. "
                                                  f"Нажмите, чтобы выбрать следующий вариант.")
            b.pack(anchor="w")

        def toggle(parent, caption, key):
            def text():
                return f"{'☑' if temp[key] else '☐'}   {caption}: {'ВКЛ' if temp[key] else 'ВЫКЛ'}"

            def press():
                temp[key] = not temp[key]
                b.config(text=text())
                self.announce(f"{caption}: {'включено' if temp[key] else 'выключено'}", force=True)

            b = self.button(parent, text(), press, kind="secondary", size=16,
                            hint=lambda: f"Переключатель. {caption}: "
                                         f"{'включено' if temp[key] else 'выключено'}.")
            b.pack(anchor="w", pady=(10, 0))

        c1 = self.card(page, "01   Голос", "Скорость и громкость речи, выбор голоса.")
        c1.pack(fill="x", pady=(0, 18))
        first = slider(c1.body, "Скорость речи", "rate", 60, 300, 10, "")
        slider(c1.body, "Громкость", "volume", 10, 100, 5, "%")
        voices = [("", "Голос системы по умолчанию")] + list(self.speaker.voices)
        cycle(c1.body, "Голос", voices, "voice_id")

        c2 = self.card(page, "02   Интервалы", "Сколько молчать между слайдами и между предложениями.")
        c2.pack(fill="x", pady=(0, 18))
        slider(c2.body, "Пауза между слайдами", "slide_pause", 0, 10, 0.5, "с")
        slider(c2.body, "Пауза между предложениями", "sentence_pause", 0, 3, 0.1, "с")

        c3 = self.card(page, "03   Что читать и подсказки", None)
        c3.pack(fill="x", pady=(0, 18))
        toggle(c3.body, "Читать заметки докладчика", "read_notes")
        toggle(c3.body, "Называть номер слайда", "read_numbers")
        toggle(c3.body, "Голосовые подсказки к кнопкам", "hints")
        cycle(c3.body, "Размер шрифта", FONT_SCALES, "font_scale")

        row = tk.Frame(page, bg=BLACK)
        row.pack(fill="x", pady=(0, 10))
        self.button(row, "✔  СОХРАНИТЬ", save, size=18).pack(side="left", padx=(0, 12))
        self.button(row, "▶  Прослушать пример", preview, kind="secondary").pack(side="left", padx=12)
        self.button(row, "Сбросить", self.reset_settings, kind="secondary").pack(side="left", padx=12)
        self.message_line(page)
        self.bind_key("<Escape>", back)

        first.focus_set()
        self.announce("Настройки озвучки. Для справки нажмите F1.", force=True)

    def reset_settings(self):
        self.settings.update(DEFAULT_SETTINGS)
        self.store.save()
        self.show_settings()
        self.announce("Настройки сброшены к стандартным.", force=True)

    # ======================================================================
    #  ЭКРАН 5: ПРОФИЛЬ
    # ======================================================================
    def show_profile(self):
        self.stop()
        self.clear()
        self.help_text = ("Профиль. В первой карточке можно изменить имя, логин и почту "
                          "и нажать Сохранить данные. Во второй — смена пароля: введите "
                          "текущий пароль и дважды новый, затем нажмите Сменить пароль. "
                          "Escape — назад.")
        page = self.page()
        u = self.store.users[self.user]
        right = self.header(page, "Мой профиль", "Личные данные и пароль")
        self.button(right, "Назад  (Esc)", self.show_main, kind="secondary", size=14).pack(side="right")

        c1 = self.card(page, "01   Личные данные", None)
        c1.pack(fill="x", pady=(0, 18))
        name = self.entry(c1.body, "Имя", value=u["name"])
        login = self.entry(c1.body, "Логин", value=self.user)
        email = self.entry(c1.body, "Электронная почта", value=u["email"])

        def save_data():
            err, new_login = self.store.update_profile(self.user, name.get(), login.get(), email.get())
            if err:
                self.message(err, error=True)
            else:
                self.user = new_login
                self.message("Данные профиля сохранены.")

        self.button(c1.body, "СОХРАНИТЬ ДАННЫЕ", save_data).pack(anchor="w", pady=(16, 0))

        c2 = self.card(page, "02   Смена пароля", "Пароль должен быть не короче шести символов.")
        c2.pack(fill="x", pady=(0, 18))
        old = self.entry(c2.body, "Текущий пароль", secret=True)
        new = self.entry(c2.body, "Новый пароль", secret=True)
        new2 = self.entry(c2.body, "Повторите новый пароль", secret=True)

        def change_pwd():
            err = self.store.change_password(self.user, old.get(), new.get(), new2.get())
            if err:
                self.message(err, error=True)
            else:
                for f in (old, new, new2):
                    f.delete(0, "end")
                self.message("Пароль изменён.")

        new2.bind("<Return>", lambda e: change_pwd())
        row = tk.Frame(c2.body, bg=SURFACE)
        row.pack(fill="x", pady=(16, 0))
        self.button(row, "СМЕНИТЬ ПАРОЛЬ", change_pwd).pack(side="left")
        self.add_show_password(row, [old, new, new2]).pack(side="left", padx=14)

        self.message_line(page)
        self.bind_key("<Escape>", self.show_main)
        name.focus_set()
        self.announce("Профиль. Для справки нажмите F1.", force=True)

    # ======================================================================
    def quit(self):
        self.speaker.stop()
        self.root.destroy()


def main():
    # Чёткий текст на мониторах с масштабом больше 100%
    if sys.platform == "win32":
        try:
            import ctypes
            ctypes.windll.shcore.SetProcessDpiAwareness(1)
        except Exception:
            pass
    root = tk.Tk()
    SlideVoiceApp(root)
    root.mainloop()


if __name__ == "__main__":
    main()
