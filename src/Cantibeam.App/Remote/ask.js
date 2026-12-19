"use strict";
// Sends a question to the operator. The page says whether questions are taken now.
const $ = id => document.getElementById(id);
const message = id => $(id).content.textContent;

async function refresh() {
  try {
    const open = (await (await fetch("/api/ask")).json()).open;
    $("form").classList.toggle("hidden", !open);
    $("closed").classList.toggle("hidden", open);
  } catch {
    // Off the network for a moment: the next try says.
  }
}

$("form").addEventListener("submit", async event => {
  event.preventDefault();
  $("send").disabled = true;
  $("result").className = "";
  $("result").textContent = "";
  try {
    const answer = await fetch("/api/ask", {
      method: "POST",
      headers: { "Content-Type": "application/json", "X-Cantibeam": "1" },
      body: JSON.stringify({ text: $("text").value, name: $("name").value }),
    });
    if (answer.ok) {
      $("text").value = "";
      $("result").textContent = message("sent");
    } else {
      $("result").className = "error";
      $("result").textContent = (await answer.json()).error;
    }
  } catch {
    $("result").className = "error";
    $("result").textContent = message("offline");
  }

  $("send").disabled = false;
  refresh();
});

refresh();
setInterval(() => { if (!document.hidden) refresh(); }, 10000);
