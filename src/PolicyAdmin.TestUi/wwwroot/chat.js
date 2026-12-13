// Composer behaviour Blazor can't do on its own: stop Enter from adding a new line (Blazor can't decide
// per key whether to preventDefault; its own keydown handler does the sending), and grow the textarea
// with its content up to a limit.
export function initComposer(textarea) {
    textarea.addEventListener("input", () => resize(textarea));
    textarea.addEventListener("keydown", e => {
        if (e.key === "Enter" && !e.shiftKey && !e.isComposing) e.preventDefault();
    });
}

// Also called from .NET after Blazor changes the value (sending clears it, an example fills it).
export function resize(textarea) {
    textarea.style.height = "auto";
    textarea.style.height = Math.min(textarea.scrollHeight, 220) + "px";
}

export function scrollToBottom(el) {
    el.scrollTo({ top: el.scrollHeight, behavior: "smooth" });
}

export async function copyText(text) {
    try { await navigator.clipboard.writeText(text); } catch { /* clipboard blocked: ignore */ }
}
