(() => {
    const modalElement = document.getElementById("confirmAction");
    const submitButton = document.getElementById("confirmActionSubmit");
    if (!modalElement || !submitButton || !window.bootstrap) return;

    const modal = bootstrap.Modal.getOrCreateInstance(modalElement);
    let activeForm;
    document.addEventListener("submit", event => {
        const form = event.target;
        if (!(form instanceof HTMLFormElement) || !form.dataset.confirm || form.dataset.confirmed === "true") return;
        event.preventDefault();
        activeForm = form;
        document.getElementById("confirmActionMessage").textContent = form.dataset.confirm;
        modal.show();
    });
    submitButton.addEventListener("click", () => {
        if (!activeForm) return;
        activeForm.dataset.confirmed = "true";
        modal.hide();
        activeForm.requestSubmit();
        activeForm = undefined;
    });
})();
