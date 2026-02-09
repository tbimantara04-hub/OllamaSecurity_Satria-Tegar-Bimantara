async function login() {
    const username = document.getElementById("username").value;
    const password = document.getElementById("password").value;
    const errorDiv = document.getElementById("error");

    errorDiv.textContent = "";

    try {
        const res = await fetch("/api/login", {
            method: "POST",
            headers: {
                "Content-Type": "application/json"
            },
            body: JSON.stringify({ username, password })
        });

        if (!res.ok) {
            throw new Error("Login gagal");
        }

        const data = await res.json();
        localStorage.setItem("token", data.token);

        // redirect ke chat
        window.location.href = "/chat.html";

    } catch (err) {
        errorDiv.textContent = err.message;
    }
}
