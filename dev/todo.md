# To do

- Try by hand what no test covers: `/` with the Chinese IME, recording keys in Settings > Keyboard, the pointer over the
  search options, clicks on the card strip, selecting several cards, number badges, a deleted screenshot's file.

Known gaps:

- es, ru and he lack the new strings and show English.
- `/` is matched by virtual key 0xBF: on layouts where / is Shift+7 (German) it types a / instead of opening the search.
- The floats' close button shows on hover only, so touch and pen cannot reach it; it can overlap the text float's scrollbar.
- Delete listed settles a pending search first, so it can delete the cards of text typed under 0.4 s ago.
- Day headings use the present UTC offset for older times: near a DST change a card may land a day off near midnight.
- Selecting several cards assumes WinUI selects at press and raises ItemClick at release.
- Card menus and the footer keep showing the default keys of Paste, Pin, Delete, View, Edit and Float after they are changed.
- No tests for the hook reinstall, number badges, the Settings export and import dialogs or the card strip.
