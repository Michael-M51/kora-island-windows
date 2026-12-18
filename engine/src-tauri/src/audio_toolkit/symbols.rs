use once_cell::sync::Lazy;
use regex::Regex;
use std::borrow::Cow;

// These are Unicode characters, independent of keyboard layout and code page.
const SYMBOLS: &[(&str, &[&str])] = &[
    ("±", &["plus or minus", "plus minus", "plus and minus"]),
    ("∓", &["minus or plus", "minus plus"]),
    ("√", &["square root", "square root of", "radical"]),
    ("∛", &["cube root", "cube root of", "cubed root"]),
    ("²", &["squared", "superscript two", "superscript 2"]),
    ("³", &["cubed", "superscript three", "superscript 3"]),
    ("¹", &["superscript one", "superscript 1"]),
    ("₂", &["subscript two", "subscript 2"]),
    ("+", &["plus"]),
    ("−", &["minus"]),
    (
        "×",
        &["times", "multiplied by", "multiplication", "multiply"],
    ),
    ("÷", &["divided by", "division", "divide"]),
    ("=", &["equals", "equal to", "equal"]),
    (
        "≠",
        &["not equal to", "not equal", "does not equal", "not equals"],
    ),
    (
        "≈",
        &[
            "approximately equal to",
            "approximately equal",
            "approximately equals",
        ],
    ),
    ("≤", &["less than or equal to", "less than or equal"]),
    ("≥", &["greater than or equal to", "greater than or equal"]),
    ("<", &["less than"]),
    (">", &["greater than"]),
    ("∞", &["infinity"]),
    ("π", &["pi"]),
    ("°", &["degree", "degrees"]),
    ("∑", &["summation", "sum"]),
    ("∫", &["integral"]),
    ("∆", &["increment"]),
    ("δ", &["delta"]),
    ("α", &["alpha"]),
    ("β", &["beta"]),
    ("θ", &["theta"]),
    ("μ", &["mu", "micro"]),
    ("σ", &["sigma"]),
    ("Ω", &["ohm", "omega"]),
    ("½", &["one half", "1 half"]),
    ("¼", &["one quarter", "1 quarter"]),
    ("¾", &["three quarters", "3 quarters"]),
    ("·", &["middle dot", "dot product"]),
    ("→", &["right arrow"]),
    ("←", &["left arrow"]),
    ("©", &["copyright"]),
    ("®", &["registered trademark"]),
    ("™", &["trademark"]),
    ("€", &["euro"]),
    ("£", &["pound sterling"]),
    ("¢", &["cent"]),
    ("¥", &["yen"]),
    ("%", &["percent"]),
];

static COMMAND: Lazy<Regex> = Lazy::new(|| {
    let mut names: Vec<_> = SYMBOLS.iter().flat_map(|(_, names)| *names).collect();
    // Prefer "plus or minus" to "plus", and accept hyphenated transcripts.
    names.sort_by_key(|name| std::cmp::Reverse(name.len()));
    let alternatives = names
        .iter()
        .map(|name| regex::escape(name).replace(' ', "[ -]"))
        .collect::<Vec<_>>()
        .join("|");
    Regex::new(&format!(
        r"(?i)\b(?:(alt[ -]?code(?: for)?)[,:]? )?({alternatives})\b(?: (sign|symbol)\b)?"
    ))
    .expect("valid symbol names")
});

fn number(word: &str) -> Option<usize> {
    match super::text::spoken_amount(word) {
        Some(("", n)) => Some(n),
        _ => None,
    }
}

fn gap_value(gap: &str) -> &str {
    gap.trim_matches([' ', '.', ',', '!', '?', '(', ')'])
}

// Only convert spelled-out numbers in math. Keep spacing and punctuation
// outside the operand, including decimal points in existing numerals.
fn push_gap(out: &mut String, gap: &str, math: bool) {
    let word = gap_value(gap);
    if math && !word.is_empty() {
        if let Some(n) = number(word) {
            out.push_str(&gap.replacen(word, &n.to_string(), 1));
            return;
        }
    }
    out.push_str(gap);
}

// "a" and "I" are usually words in prose, but valid variables in equations.
fn operand(word: &str, equation: bool) -> bool {
    static VALUE: Lazy<Regex> = Lazy::new(|| {
        Regex::new(r"(?i)^(?:[a-zπθ]|[0-9]+(?:[.,][0-9]+)?)$").expect("valid math operand")
    });
    (equation || !matches!(word, "a" | "A" | "I" | "i"))
        && (VALUE.is_match(word) || number(word).is_some())
}

pub(crate) enum Dictation<'a> {
    Notation(String),
    Text(Cow<'a, str>),
}

/// A name alone, "alt code <name>" or "<name> symbol" is explicit. Bare
/// names in sentences need mathematical context to avoid changing prose.
pub(crate) fn format_symbols(text: &str) -> Dictation<'_> {
    let commands: Vec<_> = COMMAND.captures_iter(text).collect();
    if commands.is_empty() {
        return Dictation::Text(Cow::Borrowed(text));
    }

    // Only skip sentence formatting when every gap between commands is
    // punctuation or an operand. This also handles a list of symbol names.
    let notation = COMMAND.split(text).all(|gap| {
        let value = gap_value(gap);
        value.is_empty() || operand(value, true)
    });
    let multiple = commands.len() > 1;

    let mut out = String::new();
    let mut start = 0;
    for captures in commands {
        let command = captures.get(0).expect("whole command");
        let name = captures[2].to_ascii_lowercase().replace('-', " ");
        let Some(&(symbol, _)) = SYMBOLS
            .iter()
            .find(|(_, names)| names.contains(&name.as_str()))
        else {
            continue;
        };
        // Let the percentage formatter handle plain "percent" and amounts.
        if symbol == "%" && captures.get(1).is_none() {
            continue;
        }

        let before = &text[start..command.start()];
        let after = &text[command.end()..];
        let explicit = captures.get(1).is_some() || captures.get(3).is_some();
        let root = matches!(symbol, "√" | "∛");
        let power = matches!(symbol, "¹" | "²" | "³" | "₂");
        let left = before.split_whitespace().next_back().unwrap_or_default();
        let next = after
            .split_whitespace()
            .next()
            .unwrap_or_default()
            .trim_end_matches(['.', ',', '!', '?']);
        let has_left = operand(left, notation)
            || left.ends_with(')')
            || (left.is_empty() && out.ends_with(['²', '³']));
        let has_right = operand(next, notation);
        let infix = matches!(
            symbol,
            "±" | "∓" | "+" | "−" | "×" | "÷" | "=" | "≠" | "≈" | "≤" | "≥" | "<" | ">"
        );
        let contextual = (root && has_right)
            || (power && has_left)
            || (infix && has_left && has_right)
            || (symbol == "±" && has_right);
        let standalone = before.is_empty() && gap_value(after).is_empty();
        if !(explicit || standalone || contextual || (notation && multiple)) {
            continue;
        }

        let gap = if (power || symbol == "°") && has_left {
            before.trim_end()
        } else {
            before
        };
        push_gap(&mut out, gap, notation || contextual);
        out.push_str(symbol);
        start = if root && has_right {
            text.len() - after.trim_start().len()
        } else {
            command.end()
        };
    }
    if start == 0 {
        return Dictation::Text(Cow::Borrowed(text));
    }
    let math = notation || out.ends_with(['√', '∛', '±']);
    push_gap(&mut out, &text[start..], math);
    if notation {
        out.truncate(out.trim_end_matches(['.', '!', '?']).len());
        Dictation::Notation(out)
    } else {
        Dictation::Text(Cow::Owned(out))
    }
}
