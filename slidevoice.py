# -*- coding: utf-8 -*-
"""
SlideVoice — приложение для озвучивания презентаций PowerPoint (.pptx)
для слабовидящих людей.

Что умеет:
  * заставка «SlideVoice» жёлтым цветом на чёрном фоне;
  * регистрация и вход (пароли хранятся только в виде хэша);
  * профиль: смена имени, логина, e-mail и пароля;
  * настройки озвучки: скорость, громкость, голос, паузы между слайдами
    и между предложениями, чтение заметок докладчика;
  * озвучивание презентации и сохранение озвучки в один WAV-файл
    с файлом таймингов слайдов;
  * доступность: крупный шрифт, высокий контраст, толстая рамка фокуса,
    голосовые подсказки к каждой кнопке, управление с клавиатуры.

Запуск:  python slidevoice.py
Нужны библиотеки:  pip install python-pptx pyttsx3
"""

import hashlib          # для хэширования паролей
import json             # для хранения пользователей в файле
import os
import queue            # очередь сообщений между потоками
import re
import secrets          # для генерации «соли» пароля
import tempfile
import threading        # речь работает в отдельном потоке, чтобы окно не зависало
import time
import wave             # склейка WAV-файлов (встроенный модуль Python)
from pathlib import Path

import tkinter as tk
from tkinter import filedialog

# ---------------------------------------------------------------------------
#  ЦВЕТА И ОБЩИЕ НАСТРОЙКИ
# ---------------------------------------------------------------------------
BLACK = "#000000"
YELLOW = "#FFD600"      # основной жёлтый
WHITE = "#FFFFFF"       # цвет элемента, на котором стоит фокус
GRAY = "#2A2A2A"        # фон полей ввода и дорожек ползунков
RED = "#FF6B6B"         # сообщения об ошибках (на чёрном хорошо читается)

APP_NAME = "SlideVoice"

# Папка, где хранятся данные пользователей: C:\Users\<имя>\SlideVoice
DATA_DIR = Path.home() / "SlideVoice"
USERS_FILE = DATA_DIR / "users.json"

# Настройки озвучки по умолчанию для нового пользователя
DEFAULT_SETTINGS = {
    "rate": 160,             # скорость речи (слов в минуту, примерно)
    "volume": 100,           # громкость в процентах
    "slide_pause": 2.0,      # пауза между слайдами, секунды
    "sentence_pause": 0.3,   # пауза между предложениями, секунды
    "voice_id": "",          # выбранный голос ("" — голос системы по умолчанию)
    "read_notes": True,      # читать заметки докладчика
    "read_numbers": True,    # говорить «Слайд 3 из 10»
    "hints": True,           # голосовые подсказки к кнопкам
    "font_scale": 1.0,       # размер шрифта: 1.0, 1.25 или 1.5
}

FONT_SCALES = [(1.0, "Крупный"), (1.25, "Очень крупный"), (1.5, "Огромный")]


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
            self.ui.put(("status", f"Записываю слайд {i + 1} из {len(slides)}…"))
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
#  ОКНО ПРИЛОЖЕНИЯ
# ---------------------------------------------------------------------------
class SlideVoiceApp:
    def __init__(self, root):
        self.root = root
        self.store = UserStore()
        self.ui_queue = queue.Queue()
        self.speaker = Speaker(self.ui_queue)

        self.user = None                  # логин вошедшего пользователя
        self.settings = dict(DEFAULT_SETTINGS)
        self.slides = []
        self.pptx_path = None
        self.current = 0                  # номер выбранного слайда
        self.narrating = False
        self.help_text = ""
        self.screen_keys = []             # горячие клавиши текущего экрана
        self.canvas = None                # прокручиваемая область (если есть)

        root.title(APP_NAME)
        root.configure(bg=BLACK)
        root.geometry("1200x850")
        root.minsize(900, 650)
        try:
            root.state("zoomed")          # на Windows — во весь экран
        except tk.TclError:
            pass

        self.container = tk.Frame(root, bg=BLACK)
        self.container.pack(fill="both", expand=True)

        root.bind_all("<F1>", lambda e: self.speak_help())
        root.protocol("WM_DELETE_WINDOW", self.quit)
        root.after(100, self.poll_queue)

        self.show_splash()

    # ===== Шрифты =========================================================
    def font(self, size, bold=False):
        size = int(size * self.settings["font_scale"])
        return ("Arial", size, "bold" if bold else "normal")

    # ===== Голос и сообщения ==============================================
    def announce(self, text, force=False):
        """Произносит подсказку, если они включены и сейчас не идёт озвучивание."""
        if self.narrating:
            return
        if force or self.settings["hints"]:
            self.speaker.say(text)

    def message(self, text, error=False):
        """Показывает сообщение крупно на экране и проговаривает его."""
        if getattr(self, "msg_label", None) and self.msg_label.winfo_exists():
            self.msg_label.config(text=text, fg=RED if error else YELLOW)
        self.announce(text, force=True)

    def speak_help(self):
        if self.help_text:
            self.announce(self.help_text, force=True)

    # ===== Очередь сообщений из потока речи ==============================
    def poll_queue(self):
        try:
            while True:
                msg = self.ui_queue.get_nowait()
                kind = msg[0]
                if kind == "slide":
                    self.select_slide(msg[1], speak=False)
                    self.set_status(f"Читаю слайд {msg[1] + 1} из {len(self.slides)}")
                elif kind == "status":
                    self.set_status(msg[1])
                elif kind == "narration_end":
                    self.narrating = False
                    if msg[1] and self.slides:
                        self.set_status("Презентация озвучена полностью")
                        self.announce("Презентация озвучена полностью.", force=True)
                elif kind == "saved":
                    self.narrating = False
                    self.set_status("Аудио сохранено")
                    self.message(f"Готово. Аудио сохранено в файл {Path(msg[1]).name}. "
                                 f"Рядом лежит файл с временем начала каждого слайда.")
                elif kind == "error":
                    self.narrating = False
                    self.set_status(msg[1])
                    self.message(msg[1], error=True)
        except queue.Empty:
            pass
        self.root.after(100, self.poll_queue)

    def set_status(self, text):
        if getattr(self, "status_label", None) and self.status_label.winfo_exists():
            self.status_label.config(text=text)

    # ===== Переключение экранов ==========================================
    def clear(self):
        for seq in self.screen_keys:
            self.root.unbind(seq)
        self.screen_keys = []
        self.canvas = None
        self.msg_label = None
        self.status_label = None
        for w in self.container.winfo_children():
            w.destroy()

    def bind_key(self, seq, func):
        self.root.bind(seq, lambda e: (func(), "break")[1])
        self.screen_keys.append(seq)

    def scroll_area(self):
        """Создаёт прокручиваемую область (если экран не помещается)."""
        canvas = tk.Canvas(self.container, bg=BLACK, highlightthickness=0)
        bar = tk.Scrollbar(self.container, orient="vertical", command=canvas.yview,
                           width=24, bg=YELLOW, troughcolor=BLACK)
        inner = tk.Frame(canvas, bg=BLACK)
        win = canvas.create_window((0, 0), window=inner, anchor="n")
        inner.bind("<Configure>", lambda e: canvas.configure(scrollregion=canvas.bbox("all")))
        canvas.bind("<Configure>", lambda e: canvas.coords(win, e.width // 2, 0))
        canvas.configure(yscrollcommand=bar.set)
        bar.pack(side="right", fill="y")
        canvas.pack(side="left", fill="both", expand=True)
        self.root.bind_all("<MouseWheel>",
                           lambda e: canvas.winfo_exists() and canvas.yview_scroll(-e.delta // 120, "units"))
        self.canvas, self.inner = canvas, inner
        return inner

    def scroll_into_view(self, widget):
        """При переходе Tab-ом прокручивает экран к элементу в фокусе."""
        if not self.canvas or not self.canvas.winfo_exists():
            return
        try:
            y = widget.winfo_rooty() - self.inner.winfo_rooty()
            total = max(self.inner.winfo_height(), 1)
            top = self.canvas.canvasy(0)
            view = self.canvas.winfo_height()
            if y < top or y + widget.winfo_height() > top + view:
                self.canvas.yview_moveto(max(0, (y - 60) / total))
        except tk.TclError:
            pass

    # ===== Готовые элементы интерфейса ===================================
    def _focus_style(self, widget, hint, normal_bg, normal_fg):
        """Элемент в фокусе становится белым и проговаривает свою подсказку."""
        def on_in(_):
            widget.config(bg=WHITE, fg=BLACK)
            self.scroll_into_view(widget)
            if hint:
                self.announce(hint() if callable(hint) else hint)

        def on_out(_):
            widget.config(bg=normal_bg, fg=normal_fg)

        widget.bind("<FocusIn>", on_in)
        widget.bind("<FocusOut>", on_out)
        if hint:
            widget.bind("<Enter>", lambda e: self.announce(hint() if callable(hint) else hint))

    def button(self, parent, text, command, hint=None, size=20):
        b = tk.Button(parent, text=text, command=command, font=self.font(size, True),
                      bg=YELLOW, fg=BLACK, activebackground=WHITE, activeforeground=BLACK,
                      relief="flat", bd=0, padx=24, pady=12, cursor="hand2",
                      highlightthickness=5, highlightbackground=BLACK, highlightcolor=WHITE,
                      takefocus=1)
        self._focus_style(b, hint or (lambda: f"Кнопка. {b.cget('text')}"), YELLOW, BLACK)
        b.bind("<Return>", lambda e: command())
        return b

    def label(self, parent, text, size=20, bold=False, fg=YELLOW, **kw):
        return tk.Label(parent, text=text, font=self.font(size, bold), bg=BLACK, fg=fg,
                        justify="left", **kw)

    def entry(self, parent, caption, show=None, value=""):
        """Подпись + поле ввода. Возвращает поле."""
        self.label(parent, caption, 20, True).pack(anchor="w", pady=(16, 4))
        e = tk.Entry(parent, font=self.font(24), bg=GRAY, fg=YELLOW, insertbackground=YELLOW,
                     insertwidth=4, relief="flat", width=30, show=show or "",
                     highlightthickness=4, highlightbackground=YELLOW, highlightcolor=WHITE)
        e.insert(0, value)
        e.pack(anchor="w", ipady=8, fill="x")
        hint = f"Поле ввода. {caption}" + (". Пароль" if show else "")
        # В фокусе текст поля становится белым, а подпись проговаривается
        e.bind("<FocusIn>", lambda ev: (e.config(fg=WHITE), self.scroll_into_view(e),
                                        self.announce(hint)))
        e.bind("<FocusOut>", lambda ev: e.config(fg=YELLOW))
        return e

    def message_area(self, parent):
        self.msg_label = self.label(parent, "", 20, True, wraplength=900)
        self.msg_label.pack(anchor="w", pady=16)

    # ======================================================================
    #  ЭКРАН 1: ЗАСТАВКА
    # ======================================================================
    def show_splash(self):
        self.clear()
        self.help_text = "Заставка. Нажмите любую клавишу, чтобы продолжить."
        box = tk.Frame(self.container, bg=BLACK)
        box.place(relx=0.5, rely=0.5, anchor="center")

        title = tk.Label(box, text="", font=self.font(96, True), bg=BLACK, fg=YELLOW)
        title.pack()
        subtitle = tk.Label(box, text="", font=self.font(28), bg=BLACK, fg=YELLOW)
        subtitle.pack(pady=20)

        # Буквы названия появляются по одной
        def type_letter(i=0):
            if not title.winfo_exists():
                return
            title.config(text=APP_NAME[:i])
            if i < len(APP_NAME):
                self.root.after(90, type_letter, i + 1)
            else:
                subtitle.config(text="Озвучивание презентаций")

        type_letter()
        self.speaker.say("СлайдВойс. Озвучивание презентаций.")

        done = {"flag": False}

        def go_next(_=None):
            if not done["flag"]:
                done["flag"] = True
                self.root.unbind("<Key>")
                self.show_auth("login")

        self.root.bind("<Key>", go_next)
        self.root.after(3200, go_next)

    # ======================================================================
    #  ЭКРАН 2: ВХОД И РЕГИСТРАЦИЯ
    # ======================================================================
    def show_auth(self, mode="login"):
        self.clear()
        page = self.scroll_area()
        page.config(padx=40, pady=30)

        self.label(page, APP_NAME, 56, True).pack(anchor="w")

        if mode == "login":
            self.help_text = ("Экран входа. Введите логин и пароль и нажмите Войти. "
                              "Если у вас нет аккаунта, нажмите Регистрация. "
                              "Переход между полями — клавиша Tab.")
            self.label(page, "Вход", 36, True).pack(anchor="w", pady=(10, 0))
            login = self.entry(page, "Логин")
            pwd = self.entry(page, "Пароль", show="●")

            def do_login():
                if self.store.check(login.get(), pwd.get()):
                    self.user = login.get().strip().lower()
                    self.settings = self.store.users[self.user]["settings"]
                    for k, v in DEFAULT_SETTINGS.items():   # на случай старых аккаунтов
                        self.settings.setdefault(k, v)
                    self.speaker.settings = self.settings
                    name = self.store.users[self.user]["name"]
                    self.show_main(greeting=f"Здравствуйте, {name}!")
                else:
                    self.message("Неверный логин или пароль. Попробуйте ещё раз.", error=True)
                    pwd.delete(0, "end")
                    pwd.focus_set()

            pwd.bind("<Return>", lambda e: do_login())
            login.bind("<Return>", lambda e: pwd.focus_set())
            first = login
            self.message_area(page)
            row = tk.Frame(page, bg=BLACK)
            row.pack(anchor="w", pady=10)
            self.button(row, "Войти", do_login).pack(side="left", padx=(0, 16))
            self.button(row, "Регистрация", lambda: self.show_auth("register")).pack(side="left")
            self.add_show_password(page, [pwd])
            intro = "Экран входа. Введите логин."
        else:
            self.help_text = ("Экран регистрации. Заполните имя, логин, электронную почту "
                              "и дважды введите пароль, затем нажмите Создать аккаунт.")
            self.label(page, "Регистрация", 36, True).pack(anchor="w", pady=(10, 0))
            name = self.entry(page, "Имя")
            login = self.entry(page, "Логин (не короче 3 символов)")
            email = self.entry(page, "Электронная почта")
            pwd = self.entry(page, "Пароль (не короче 6 символов)", show="●")
            pwd2 = self.entry(page, "Повторите пароль", show="●")

            def do_register():
                err = self.store.register(name.get(), login.get(), email.get(),
                                          pwd.get(), pwd2.get())
                if err:
                    self.message(err, error=True)
                else:
                    self.show_auth("login")
                    self.message("Аккаунт создан. Теперь войдите.")

            pwd2.bind("<Return>", lambda e: do_register())
            first = name
            self.message_area(page)
            row = tk.Frame(page, bg=BLACK)
            row.pack(anchor="w", pady=10)
            self.button(row, "Создать аккаунт", do_register).pack(side="left", padx=(0, 16))
            self.button(row, "Назад ко входу", lambda: self.show_auth("login")).pack(side="left")
            self.add_show_password(page, [pwd, pwd2])
            intro = "Экран регистрации. Введите имя."

        first.focus_set()
        self.announce(intro + " Для справки нажмите F1.", force=True)

    def add_show_password(self, parent, fields):
        """Кнопка «Показать пароль» — удобно, если трудно рассмотреть точки."""
        state = {"shown": False}

        def toggle():
            state["shown"] = not state["shown"]
            for f in fields:
                f.config(show="" if state["shown"] else "●")
            b.config(text="Скрыть пароль" if state["shown"] else "Показать пароль")
            self.announce("Пароль показан" if state["shown"] else "Пароль скрыт", force=True)

        b = self.button(parent, "Показать пароль", toggle, size=16)
        b.pack(anchor="w", pady=6)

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
        page = tk.Frame(self.container, bg=BLACK, padx=30, pady=20)
        page.pack(fill="both", expand=True)

        # --- Верхняя строка: название и кнопки профиля ---
        top = tk.Frame(page, bg=BLACK)
        top.pack(fill="x")
        self.label(top, APP_NAME, 40, True).pack(side="left")
        self.button(top, "Выйти", self.logout, size=16).pack(side="right", padx=6)
        self.button(top, "Профиль (F3)", self.show_profile, size=16).pack(side="right", padx=6)
        self.button(top, "Настройки (F2)", self.show_settings, size=16).pack(side="right", padx=6)

        # --- Кнопки управления ---
        controls = tk.Frame(page, bg=BLACK)
        controls.pack(fill="x", pady=14)
        b_open = self.button(controls, "Открыть (Ctrl+O)", self.open_file)
        b_open.pack(side="left", padx=(0, 10))
        self.button(controls, "▶ Озвучить (F5)", self.play).pack(side="left", padx=10)
        self.button(controls, "■ Стоп (Esc)", self.stop).pack(side="left", padx=10)
        self.button(controls, "◀ Назад", lambda: self.step(-1),
                    hint="Кнопка. Предыдущий слайд. Клавиша Page Up").pack(side="left", padx=10)
        self.button(controls, "Вперёд ▶", lambda: self.step(1),
                    hint="Кнопка. Следующий слайд. Клавиша Page Down").pack(side="left", padx=10)
        self.button(controls, "Сохранить аудио (Ctrl+S)", self.save_audio).pack(side="left", padx=10)

        # --- Строка состояния: крупно, что происходит ---
        self.status_label = tk.Label(page, text="Откройте презентацию: Ctrl+O",
                                     font=self.font(22, True), fg=BLACK, bg=YELLOW,
                                     padx=14, pady=8, anchor="w")
        self.status_label.pack(fill="x", pady=(0, 14))

        # --- Список слайдов слева и текст слайда справа ---
        body = tk.Frame(page, bg=BLACK)
        body.pack(fill="both", expand=True)
        body.columnconfigure(0, weight=1)
        body.columnconfigure(1, weight=2)
        body.rowconfigure(1, weight=1)

        self.label(body, "Слайды", 22, True).grid(row=0, column=0, sticky="w")
        self.label(body, "Текст слайда", 22, True).grid(row=0, column=1, sticky="w", padx=(20, 0))

        self.listbox = tk.Listbox(body, font=self.font(20), bg=BLACK, fg=YELLOW,
                                  selectbackground=YELLOW, selectforeground=BLACK,
                                  highlightthickness=5, highlightbackground=GRAY,
                                  highlightcolor=WHITE, relief="flat", activestyle="none",
                                  exportselection=False)
        self.listbox.grid(row=1, column=0, sticky="nsew")
        self.listbox.bind("<<ListboxSelect>>", self.on_list_select)
        self.listbox.bind("<Return>", lambda e: self.play())
        self.listbox.bind("<FocusIn>", lambda e: self.announce(
            "Список слайдов. Стрелками выберите слайд, Enter — озвучить с него."
            if self.slides else "Список слайдов пуст. Откройте презентацию."))

        self.textbox = tk.Text(body, font=self.font(22), bg=BLACK, fg=YELLOW, wrap="word",
                               relief="flat", padx=16, pady=12, spacing2=6,
                               highlightthickness=5, highlightbackground=GRAY,
                               highlightcolor=WHITE, insertbackground=YELLOW)
        self.textbox.grid(row=1, column=1, sticky="nsew", padx=(20, 0))
        self.textbox.config(state="disabled")
        self.textbox.bind("<Tab>", lambda e: (e.widget.tk_focusNext().focus_set(), "break")[1])
        self.textbox.bind("<FocusIn>", lambda e: self.announce(
            "Текст слайда. " + self.textbox.get("1.0", "end").strip()))

        # --- Горячие клавиши ---
        self.bind_key("<Control-o>", self.open_file)
        self.bind_key("<Control-O>", self.open_file)
        self.bind_key("<Control-s>", self.save_audio)
        self.bind_key("<Control-S>", self.save_audio)
        self.bind_key("<F5>", self.play)
        self.bind_key("<Escape>", self.stop)
        self.bind_key("<Next>", lambda: self.step(1))       # Page Down
        self.bind_key("<Prior>", lambda: self.step(-1))     # Page Up
        self.bind_key("<F2>", self.show_settings)
        self.bind_key("<F3>", self.show_profile)

        if self.slides:                   # вернулись из настроек — показываем ту же презентацию
            self.fill_slides()
            self.select_slide(self.current, speak=False)
            self.set_status(f"Открыта презентация: {Path(self.pptx_path).name}")

        b_open.focus_set()
        text = (greeting + " " if greeting else "") + "Главный экран. Для справки по клавишам нажмите F1."
        self.announce(text, force=True)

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
        self.set_status(f"Открыта презентация: {Path(path).name}")
        self.announce(f"Презентация открыта. Слайдов: {len(slides)}. "
                      f"Нажмите F5, чтобы начать озвучивание.", force=True)
        self.listbox.focus_set()

    def fill_slides(self):
        self.listbox.delete(0, "end")
        for i, s in enumerate(self.slides):
            self.listbox.insert("end", f" {i + 1}. {s['title'] or 'Без заголовка'}")

    def select_slide(self, index, speak=True):
        if not self.slides or not getattr(self, "listbox", None) or not self.listbox.winfo_exists():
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
            self.speaker.stop()
            self.set_status("Озвучивание остановлено")
        else:
            self.speaker.stop()

    def save_audio(self):
        if not self.slides:
            self.message("Сначала откройте презентацию.", error=True)
            return
        self.stop()
        default = Path(self.pptx_path).stem + "_озвучка.wav"
        path = filedialog.asksaveasfilename(title="Сохранить озвучку", defaultextension=".wav",
                                            initialfile=default,
                                            filetypes=[("Аудио WAV", "*.wav")])
        if not path:
            return
        self.narrating = True        # чтобы подсказки не мешали записи
        self.speaker.save(self.slides, path)

    def logout(self):
        self.stop()
        self.user = None
        self.slides = []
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
                          "Ползунки двигаются стрелками влево и вправо. "
                          "Кнопка Прослушать пример озвучит фразу с новыми настройками. "
                          "Не забудьте нажать Сохранить. Escape — назад без сохранения.")
        page = self.scroll_area()
        page.config(padx=40, pady=30)
        temp = dict(self.settings)              # меняем копию, пока не нажали «Сохранить»

        self.label(page, "Настройки озвучки", 40, True).pack(anchor="w", pady=(0, 10))

        def slider(caption, key, frm, to, step, unit, fmt=lambda v: f"{v:g}"):
            self.label(page, caption, 22, True).pack(anchor="w", pady=(18, 0))
            var = tk.DoubleVar(value=temp[key])
            pending = {"id": None}

            def changed(_):
                temp[key] = int(var.get()) if step >= 1 else round(var.get(), 1)
                if pending["id"]:
                    self.root.after_cancel(pending["id"])
                # Значение проговаривается, когда пользователь перестал двигать ползунок
                pending["id"] = self.root.after(350, lambda: self.announce(f"{fmt(temp[key])} {unit}"))

            s = tk.Scale(page, from_=frm, to=to, resolution=step, orient="horizontal",
                         variable=var, command=changed, length=700, width=34, sliderlength=50,
                         font=self.font(18, True), bg=BLACK, fg=YELLOW, troughcolor=GRAY,
                         activebackground=WHITE, highlightthickness=5,
                         highlightbackground=BLACK, highlightcolor=WHITE, bd=0,
                         sliderrelief="flat")
            s.config(bg=BLACK)
            s.pack(anchor="w")
            s.bind("<FocusIn>", lambda e: (self.scroll_into_view(s), self.announce(
                f"Ползунок. {caption}. Сейчас {fmt(temp[key])} {unit}. Меняйте стрелками.")))
            return s

        first = slider("Скорость речи", "rate", 60, 300, 10, "")
        slider("Громкость", "volume", 10, 100, 5, "процентов")
        slider("Пауза между слайдами (секунды)", "slide_pause", 0, 10, 0.5, "секунды")
        slider("Пауза между предложениями (секунды)", "sentence_pause", 0, 3, 0.1, "секунды")

        # --- Выбор голоса: кнопка перебирает голоса по кругу ---
        self.label(page, "Голос", 22, True).pack(anchor="w", pady=(18, 4))
        voices = [("", "Голос системы по умолчанию")] + list(self.speaker.voices)
        ids = [v[0] for v in voices]
        idx = {"i": ids.index(temp["voice_id"]) if temp["voice_id"] in ids else 0}

        def next_voice():
            idx["i"] = (idx["i"] + 1) % len(voices)
            temp["voice_id"] = voices[idx["i"]][0]
            vb.config(text=voices[idx["i"]][1])
            self.announce(f"Голос: {voices[idx['i']][1]}", force=True)

        vb = self.button(page, voices[idx["i"]][1], next_voice, size=18,
                         hint=lambda: f"Кнопка выбора голоса. Сейчас {voices[idx['i']][1]}. "
                                      f"Нажмите, чтобы выбрать следующий.")
        vb.pack(anchor="w")

        # --- Переключатели Вкл/Выкл ---
        def toggle(caption, key):
            def text():
                return f"{caption}: {'ВКЛ' if temp[key] else 'ВЫКЛ'}"

            def press():
                temp[key] = not temp[key]
                b.config(text=text())
                self.announce(text(), force=True)

            b = self.button(page, text(), press, size=18,
                            hint=lambda: f"Переключатель. {text()}. Нажмите, чтобы изменить.")
            b.pack(anchor="w", pady=(14, 0))

        toggle("Читать заметки докладчика", "read_notes")
        toggle("Называть номер слайда", "read_numbers")
        toggle("Голосовые подсказки к кнопкам", "hints")

        # --- Размер шрифта ---
        self.label(page, "Размер шрифта", 22, True).pack(anchor="w", pady=(18, 4))
        scales = [f[0] for f in FONT_SCALES]
        fi = {"i": scales.index(temp["font_scale"]) if temp["font_scale"] in scales else 0}

        def next_font():
            fi["i"] = (fi["i"] + 1) % len(FONT_SCALES)
            temp["font_scale"] = FONT_SCALES[fi["i"]][0]
            fb.config(text=FONT_SCALES[fi["i"]][1])
            self.announce(f"Шрифт: {FONT_SCALES[fi['i']][1]}. Применится после сохранения.",
                          force=True)

        fb = self.button(page, FONT_SCALES[fi["i"]][1], next_font, size=18,
                         hint=lambda: f"Кнопка размера шрифта. Сейчас {FONT_SCALES[fi['i']][1]}.")
        fb.pack(anchor="w")

        # --- Кнопки внизу ---
        self.message_area(page)

        def preview_wrapper():
            # Пример озвучивается как маленький «слайд» — так слышны и скорость, и паузы
            sample = [{"title": "Пример озвучки",
                       "body": "Так будет звучать ваша презентация. Между предложениями есть пауза.",
                       "notes": ""}]
            self.speaker.settings = temp
            self.speaker.narrate(sample, 0)
            self.narrating = False

        def save():
            self.settings.update(temp)
            self.speaker.settings = self.settings
            self.store.save()
            self.show_main()
            self.announce("Настройки сохранены.", force=True)

        def back():
            self.speaker.settings = self.settings
            self.show_main()

        row = tk.Frame(page, bg=BLACK)
        row.pack(anchor="w", pady=20)
        self.button(row, "▶ Прослушать пример", preview_wrapper).pack(side="left", padx=(0, 14))
        self.button(row, "Сохранить", save).pack(side="left", padx=14)
        self.button(row, "Назад (Esc)", back).pack(side="left", padx=14)
        self.button(row, "Сбросить", lambda: self.reset_settings(), size=16).pack(side="left", padx=14)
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
        self.help_text = ("Профиль. Вверху можно изменить имя, логин и почту и нажать "
                          "Сохранить данные. Ниже — смена пароля: введите текущий пароль "
                          "и дважды новый, затем нажмите Сменить пароль. Escape — назад.")
        page = self.scroll_area()
        page.config(padx=40, pady=30)
        u = self.store.users[self.user]

        self.label(page, "Профиль", 40, True).pack(anchor="w")
        self.label(page, "Личные данные", 28, True).pack(anchor="w", pady=(16, 0))
        name = self.entry(page, "Имя", value=u["name"])
        login = self.entry(page, "Логин", value=self.user)
        email = self.entry(page, "Электронная почта", value=u["email"])

        def save_data():
            err, new_login = self.store.update_profile(self.user, name.get(), login.get(),
                                                       email.get())
            if err:
                self.message(err, error=True)
            else:
                self.user = new_login
                self.message("Данные профиля сохранены.")

        self.button(page, "Сохранить данные", save_data).pack(anchor="w", pady=14)

        self.label(page, "Смена пароля", 28, True).pack(anchor="w", pady=(24, 0))
        old = self.entry(page, "Текущий пароль", show="●")
        new = self.entry(page, "Новый пароль (не короче 6 символов)", show="●")
        new2 = self.entry(page, "Повторите новый пароль", show="●")

        def change_pwd():
            err = self.store.change_password(self.user, old.get(), new.get(), new2.get())
            if err:
                self.message(err, error=True)
            else:
                for f in (old, new, new2):
                    f.delete(0, "end")
                self.message("Пароль изменён.")

        new2.bind("<Return>", lambda e: change_pwd())
        self.button(page, "Сменить пароль", change_pwd).pack(anchor="w", pady=14)
        self.add_show_password(page, [old, new, new2])

        self.message_area(page)
        self.button(page, "Назад (Esc)", self.show_main).pack(anchor="w", pady=10)
        self.bind_key("<Escape>", self.show_main)

        name.focus_set()
        self.announce("Профиль. Для справки нажмите F1.", force=True)

    # ======================================================================
    def quit(self):
        self.speaker.stop()
        self.root.destroy()


def main():
    root = tk.Tk()
    SlideVoiceApp(root)
    root.mainloop()


if __name__ == "__main__":
    main()
