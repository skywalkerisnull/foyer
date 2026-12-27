// A file too big to keep is said so as it's chosen, before it's sent over somebody's phone. The server checks too.
document.addEventListener("change", e => {
    const input = e.target;
    if (!(input instanceof HTMLInputElement) || !input.dataset.most) return;
    const said = [...input.files].some(f => f.size > Number(input.dataset.most)) ? input.dataset.tooBig : "";
    const words = document.getElementById("paper-error");
    if (words) words.textContent = said;
});

document.addEventListener("submit", e => {
    const input = e.target.querySelector?.("input[type=file][data-most]");
    if (!input || ![...input.files].some(f => f.size > Number(input.dataset.most))) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    input.focus();
}, true);
