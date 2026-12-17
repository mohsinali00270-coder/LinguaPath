# Seed packs

Seed packs are JSON files that load content into LinguaPath from the admin panel:
**Content → Data seeding** (`/Seed`). One upload can add a language, whole courses (modules, lectures, examples,
vocabulary, questions, monthly exams), placement questions, practice items and feed posts.

## How to upload

1. Open **Data seeding** in the admin panel (SuperAdmin or ContentAdmin).
2. Select one or more `.json` files. Several files are applied in **file-name order**, so `00-…` runs before `10-…`.
3. Leave **Check only** ticked for the first run. The report lists everything that would be added, plus any errors, and nothing is saved.
4. Untick **Check only** and upload again to import.

| Option | Effect |
| --- | --- |
| Check only | Validate and report; nothing is saved. |
| Publish | New content is Published straight away. Unticked: new content is Draft and goes through the review queue. |
| Overwrite existing | Items that already exist are replaced with the file's version. Unticked: they are left alone and only missing items are added. |

Uploading the same file twice is safe. Items are matched by title (questions by type + text + prompt), so nothing is duplicated.
A file with errors is not imported at all, and the other files in the same upload still are.

## Files in `english/`

| File | Content |
| --- | --- |
| `00-english-language-placement-posts.json` | Publishes English; 15 placement questions (A1-C1); 6 feed posts |
| `10-english-speaking-month1.json` | **English Speaking (A2 → B2)**, month 1: Sounds of English; Small talk and introductions; Month 1 exam |
| `11-english-speaking-month2.json` | Month 2: Everyday situations; Opinions, agreeing and disagreeing; Month 2 exam |
| `12-english-speaking-month3.json` | Month 3: Storytelling; Discussions and presentations; Month 3 exam |
| `20-ielts-month1.json` | **IELTS Preparation (B1 → C1)**, month 1: Getting to know IELTS; Listening skills; Month 1 exam |
| `21-ielts-month2.json` | Month 2: Reading skills; Writing Task 1; Month 2 exam |
| `22-ielts-month3.json` | Month 3: Writing Task 2; Speaking Parts 1-3; Month 3 mock exam |
| `30-ielts-practice-reading.json` | 6 IELTS-style reading passages with 5-6 questions each (incl. True/False/Not Given) |
| `31-ielts-practice-writing.json` | 5 Writing Task 1 prompts (line graph, pie charts, table, process, maps) and 7 Task 2 prompts (all essay types) |
| `32-ielts-practice-listening.json` | 15 dictations modelled on Listening Sections 1-4 |
| `33-ielts-practice-speaking.json` | 12 Speaking Part 1/2/3 model answers to read aloud |
| `34-english-speaking-practice.json` | English Speaking practice library: 3 reading passages, 3 writing tasks, 8 speaking and 6 dictation sentences |

Each course month is its own file. Files that use the same course title add to the same course, so you can upload them
together or one month at a time. All IELTS material is original and is not copied from official test papers.
English Speaking examples and practice items include Urdu translations; IELTS lectures use English notes instead.

## Files in `german/`

| File | Content |
| --- | --- |
| `00-german-language-placement-posts.json` | Publishes German; 15 placement questions (A1-C1); 6 feed posts (tips, culture, word of the day) |
| `10-german-essentials-month1.json` | **German Essentials (A1 → A2)**, month 1: First steps; People and things; Month 1 exam |
| `11-german-essentials-month2.json` | Month 2: Everyday life; Around town; Month 2 exam |
| `12-german-essentials-month3.json` | Month 3: Talking about the past; Plans and opinions; Month 3 exam |
| `30-german-practice.json` | 5 reading passages (A1-B1) with questions in German, 5 writing tasks, 8 speaking and 8 dictation sentences |

German examples, practice items and reading passages come with English translations.

## Files in `russian/`

| File | Content |
| --- | --- |
| `00-russian-language-placement-posts.json` | Creates and publishes Russian (`ru`, voice `ru-RU-SvetlanaNeural`); 15 placement questions (A1-C1); 6 feed posts |
| `10-russian-essentials-month1.json` | **Russian Essentials (A1 → A2)**, month 1: The Cyrillic alphabet and first words; People and things; Month 1 exam |
| `11-russian-essentials-month2.json` | Month 2: Everyday life; Around town; Month 2 exam |
| `12-russian-essentials-month3.json` | Month 3: Talking about the past; Plans and opinions; Month 3 exam |
| `30-russian-practice.json` | 5 reading passages (A1-B1) with questions in Russian, 5 writing tasks, 8 speaking and 8 dictation sentences |

Russian isn't one of the app's built-in languages, so every Russian file carries the full `language` block. That lets **Check only** run on any file before `00` has been saved. Vocabulary includes Latin-letter pronunciation with the stressed syllable in capitals.

## Files in `french/`

| File | Content |
| --- | --- |
| `00-french-language-placement-posts.json` | Creates or updates and publishes French (`fr`, voice `fr-FR-DeniseNeural`); 15 placement questions (A1-C1); 6 feed posts |
| `10-french-essentials-month1.json` | **French Essentials (A1 → A2)**, month 1: First steps; People and things; Month 1 exam |
| `11-french-essentials-month2.json` | Month 2: Everyday life; Around town; Month 2 exam |
| `12-french-essentials-month3.json` | Month 3: Talking about the past; Plans and opinions; Month 3 exam |
| `30-french-practice.json` | 5 reading passages (A1-B1) with questions in French, 5 writing tasks, 8 speaking and 8 dictation sentences |

Like the Russian files, every French file carries the full `language` block, so **Check only** works on any file on its own.

## Files in `chinese/`

| File | Content |
| --- | --- |
| `00-chinese-language-placement-posts.json` | Publishes Chinese (Mandarin) (`zh`, which ships as Coming soon); 15 placement questions (A1-C1); 6 feed posts |
| `10-chinese-essentials-month1.json` | **Mandarin Chinese Essentials (A1 → A2)**, month 1: Sounds and first words; People and things; Month 1 exam |
| `11-chinese-essentials-month2.json` | Month 2: Everyday life; Around town; Month 2 exam |
| `12-chinese-essentials-month3.json` | Month 3: Talking about the past; Plans and opinions; Month 3 exam |
| `30-chinese-practice.json` | 5 reading passages (A1-B1) with questions, 5 writing tasks, 8 speaking and 8 short dictation sentences |

The text is in simplified characters. Pinyin with tone marks is in each word's `pronunciation` and each example's `note`; the speaking practice items have it in their `translation`. Reorder answers put spaces between the words, because the tiles are cut at spaces. Dictations are scored word by word on spaces, so an unspaced Chinese sentence is all-or-nothing; the sentences are kept short.

## Files in `spanish/`

The app already ships Spanish sample content (the course **Spanish Essentials (A1 → A2)**, its placement questions, a month 1 exam, 4 posts and 11 practice items). These files don't repeat it. They add a follow-on course with new titles, so nothing is merged into or overwrites the sample.

| File | Content |
| --- | --- |
| `00-spanish-language-placement-posts.json` | Publishes Spanish; 15 more placement questions (A1-C1); 6 new feed posts |
| `10-spanish-intermediate-month1.json` | **Spanish Intermediate (A2 → B1)**, month 1: Talking about the past; Health and advice; Month 1 exam |
| `11-spanish-intermediate-month2.json` | Month 2: Plans and the future; Work and study; Month 2 exam |
| `12-spanish-intermediate-month3.json` | Month 3: Wishes and opinions (the subjunctive); Travel and the wider world; Month 3 exam |
| `30-spanish-practice.json` | 5 reading passages (A2-B1) with questions in Spanish, 5 writing tasks, 8 speaking and 8 dictation sentences ("Dictado intermedio 1-8") |

## Files in `arabic/`

| File | Content |
| --- | --- |
| `00-arabic-language-placement-posts.json` | Publishes Arabic (`ar`, right to left; it ships as Coming soon); 15 placement questions (A1-C1); 6 feed posts |
| `10-arabic-essentials-month1.json` | **Arabic Essentials (A1 → A2)**, month 1: The Arabic alphabet; First words; Month 1 exam |
| `11-arabic-essentials-month2.json` | Month 2: People and things; Daily life; Month 2 exam |
| `12-arabic-essentials-month3.json` | Month 3: Around town and the past; Plans and opinions; Month 3 exam |
| `30-arabic-practice.json` | 5 reading passages (A1-B1) with questions, 5 writing tasks, 8 speaking and 8 dictation sentences |

The course teaches Modern Standard Arabic (الفصحى); one optional lecture compares it with the main dialects. Transliteration is in each word's `pronunciation` and each example's `note`. Vowel marks appear only where a lecture teaches them. Typed answers and dictations are written without vowel marks, because the dictation checker counts marks as part of a word.

`tests/LinguaPath.IntegrationTests/SeedImportTests.cs` imports every file in each language folder (`english/`, `german/`, `russian/`, `french/`, `chinese/`, `spanish/`, `arabic/`) into a test database. It checks
that the files are valid, that a second import adds nothing, and that the overwrite option works. Run it after you edit a file.

## Format

A file is one JSON object. Only `format` and `language.isoCode` are required. Comments (`//`) and trailing commas are
allowed. Unknown fields are refused, so a typo is reported instead of silently ignored. Enum values are written as text
(`"A2"`, `"MultipleChoice"`, `"Listening"`). The admin page has a **Download template** button with a complete example.

```jsonc
{
  "format": "linguapath-seed",
  "version": 1,
  "language": { "isoCode": "en", "name": "English", "status": "Published" },   // matched by isoCode
  "courses": [ {
      "title": "…", "description": "…", "startLevel": "A2", "endLevel": "B2",
      "modules": [ {
          "title": "…", "objective": "…", "level": "A2", "monthNo": 1,
          "lectures": [ {
              "title": "…", "topic": "Grammar", "minutes": 15, "isCore": true,
              "bodyHtml": "<h2>…</h2><p>…</p>",
              "examples":   [ { "text": "…", "translation": "…", "note": "…" } ],
              "vocabulary": [ { "word": "…", "meaning": "…", "pronunciation": "…", "partOfSpeech": "noun" } ],
              "links":      [ { "title": "…", "url": "https://…", "type": "Website" } ],
              "questions":  [ /* see below */ ],
              // optional: lesson player presenter and a real presenter video (see below)
              "presenter":  { "name": "Sara", "gender": "Female", "videoUrl": "https://cdn.example.com/lesson-1.mp4", "posterUrl": "https://…/1.jpg" }
          } ],
          "questions": [ /* module-level questions (no lecture) */ ]
      } ],
      "exams": [ {
          "title": "Month 1 exam", "monthNo": 1, "timeLimitMinutes": 30, "passMark": 60,
          "sections": [
            { "title": "Vocabulary", "skill": "Vocabulary", "count": 5 },   // Random: drawn from the month's questions
            { "title": "Speaking", "questions": [ "my-ref-1" ] }            // Fixed: questions by "ref"
          ]
      } ]
  } ],
  "placementQuestions": [ /* questions with a required "level" */ ],
  "practice": [ { "type": "Read", "level": "B1", "title": "…", "topic": "…", "text": "…", "translation": "…",
                  "questions": [ { "question": "…", "options": ["…","…"], "correct": 0, "explanation": "…" } ] } ],
  "posts": [ { "type": "Tip", "title": "…", "body": "…", "level": "A2", "tags": "a,b", "pinned": false },
             { "type": "Story", "title": "…", "body": "Ana entra.\nAna: ¡Hola!\nLuis: ¡Hola, Ana!", "presenter": { "gender": "Male" } } ]
}
```

### Lesson player

Every imported lecture and post with text is turned into presenter scenes during the import (the report shows
**Lesson player scenes**). Write lessons so they present well:

- <h2>/<h3> become new parts, <p>/<li> are split into short scenes at sentence ends, <blockquote> and lines starting
  with Tip:/Note:/Nota:/Hinweis:… become tips, table rows are read cell by cell, examples and the first 12 words are added at the end.
- Dialogues: two or more lines in a row like Ana: Hola with at least two different names. The first name speaks with the presenter's
  look and voice, the second with the other speaker's (lower or higher pitch). Put each line in its own <p>/<li> or separate them with <br>.
- presenter is optional: 
ame, gender (Female, Male, Neutral), ideoUrl (https MP4/WebM file or a YouTube link; HLS `.m3u8` plays on iPhone only) and
  posterUrl. Without it the lesson gets a default presenter pair. The look can be changed later in the admin panel (Lecture → 🎬 Lesson player).

### Questions

```jsonc
{ "ref": "optional-id", "type": "MultipleChoice", "skill": "Grammar", "level": "B1",
  "difficulty": 2, "points": 1, "stem": "…", "prompt": "…", "explanation": "…",
  "options": [ { "text": "right", "correct": true }, { "text": "wrong" } ] }
```

Answers can be written in whichever form fits the question:

| Type | Needs | Shorthand |
| --- | --- | --- |
| MultipleChoice | 2+ options, at least one correct | `options` |
| TrueFalse | True and False, one correct | `"answers": ["True"]` or `["False"]` |
| FillBlank | stem containing `___`; accepted answers | `"answers": ["is", "'s"]` |
| MatchPairs | 2+ pairs | `"pairs": { "left": "right" }` |
| ReorderWords | the correct sentence (first answer is cut into tiles) | `"answers": ["How are you today"]` |
| Translate | `prompt` = sentence to translate; accepted translations | `answers` |
| ListenChoose | `prompt` = what is read aloud; options | `options` |
| Speak | `prompt` = sentence to say | none |
| Writing | the task in `stem` | none |

If `skill` is left out, it comes from the type: Writing → Writing, Speak → Speaking, ListenChoose → Listening,
ReorderWords → Grammar, Translate → Reading, everything else → Vocabulary. If `level` is left out, the lecture's level is used.
