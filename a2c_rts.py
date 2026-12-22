"""
A2C PARA EL RTS (TFG)
=====================
Entrena un agente A2C (Advantage Actor-Critic, la versión síncrona de A3C;
Mnih et al., 2016) sobre el MISMO ejecutable de Unity que PPO, SAC y DQN:
mismas 22 observaciones, mismas 20 acciones con máscara, misma recompensa,
la IA programada como rival y el mismo presupuesto de 500.000 decisiones.

Diseño del experimento: A2C es PPO sin sus dos añadidos. Se mantienen todos
los ajustes de PPO v9 (config_ppo_gamma998.yaml) y cambia solo la regla de
actualización:
  - igual que PPO: red actor y red crítico separadas, 2 capas de 128 con
    activación Swish (la de ML-Agents), normalización de observaciones,
    gamma 0,998, GAE con lambda 0,95, coeficiente de entropía 0,01,
    Adam con lr 3e-4, y lr y entropía que bajan linealmente hasta 0,
    ventajas normalizadas en cada lote;
  - distinto de PPO: cada lote de experiencia nueva (~256 decisiones,
    tramos de 16 decisiones por agente) se usa UNA sola vez, en UN paso de
    gradiente, y sin recorte del cociente de probabilidades (sin "clipping").
    PPO reutiliza cada lote de 4.096 decisiones en 3 pasadas de 16 minilotes
    y recorta el cambio de la política.
  - recorte de la norma del gradiente a 0,5, el valor estándar de A2C.

Por qué una implementación propia: cada ejecutable tiene 4 agentes que piden
decisión a su ritmo y hay que respetar la máscara de acciones (igual que en
DQN_Npasos_rts.py, del que se reutiliza la gestión de los entornos).

Uso (desde la carpeta del proyecto, con el entorno activado):
  Probar:    python a2c_rts.py --run-id a2c_prueba --pasos 3000 --num-envs 1 --force
  Entrenar:  python a2c_rts.py --run-id a2c_v9_seed1 --seed 1
  Reanudar:  python a2c_rts.py --run-id a2c_v9_seed1 --seed 1 --resume

REINFORCE con línea base (opción --monte-carlo)
-----------------------------------------------
  python a2c_rts.py --run-id reinforce_v9_seed1 --seed 1 --monte-carlo
Es el gradiente de política de Monte Carlo (Williams, 1992) con el crítico como
línea base: cada decisión se valora con el retorno REAL de la partida hasta el
final (descontado con gamma 0,998), sin estimar nada a medias. Respecto a A2C
cambian solo dos cosas, las que definen el método: lambda = 1 y los tramos no
se cortan cada 16 decisiones sino al terminar la partida (sin bootstrap). La
ventaja es G_t - V(s_t) y el crítico aprende a predecir G_t. Todo lo demás
(red, normalización, entropía, lr, lote de 256 y un paso de gradiente por lote)
es idéntico a A2C. Como las partidas duran 100-600 decisiones y se actualiza
cada ~256, las primeras decisiones de una partida larga se tomaron con una
política unas pocas actualizaciones más antigua (desfase leve, sin corrección).

Resultados en results/<run-id>/: TensorBoard en AgenteRTS/ (con los mismos
nombres de métricas que PPO), puntos de control cada 50.000 pasos y el modelo
final en AgenteRTS.onnx, con las mismas entradas y salidas que los de
ML-Agents, para que el árbitro del torneo lo use igual que a PPO y SAC.
"""
import argparse
import glob
import os
import random
import shutil
import sys
import time
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor

import numpy as np
import torch
import torch.nn as nn
from torch.utils.tensorboard import SummaryWriter


# ---------------------------------------------------------------------------
# Configuración
# ---------------------------------------------------------------------------
def leer_argumentos():
    p = argparse.ArgumentParser(description="A2C para el RTS del TFG")
    p.add_argument("--env", default="Builds/Entrenamiento/Estrategia-TFG")
    p.add_argument("--run-id", required=True)
    p.add_argument("--seed", type=int, default=1)
    p.add_argument("--num-envs", type=int, default=4, help="ejecutables en paralelo (4 agentes cada uno)")
    p.add_argument("--base-port", type=int, default=5005)
    p.add_argument("--time-scale", type=float, default=20.0)
    p.add_argument("--capture-frame-rate", type=int, default=300)
    p.add_argument("--force", action="store_true", help="borra results/<run-id> si ya existe")
    p.add_argument("--resume", action="store_true", help="continúa desde el último punto de control")

    # Presupuesto y registro (iguales que PPO)
    p.add_argument("--pasos", type=int, default=500_000, help="decisiones totales de todos los agentes")
    p.add_argument("--summary-freq", type=int, default=10_000)
    p.add_argument("--guardar-cada", type=int, default=50_000)

    # Hiperparámetros (los de PPO v9 salvo la regla de actualización)
    p.add_argument("--gamma", type=float, default=0.998)
    p.add_argument("--lambd", type=float, default=0.95, help="lambda de GAE, igual que PPO")
    p.add_argument("--lr", type=float, default=3e-4)
    p.add_argument("--beta", type=float, default=0.01, help="coeficiente de entropía, igual que PPO")
    p.add_argument("--hidden", type=int, default=128)
    p.add_argument("--tramo", type=int, default=16, help="decisiones por agente antes de cerrar un tramo")
    p.add_argument("--lote", type=int, default=256, help="decisiones por actualización (un paso de gradiente)")
    p.add_argument("--coef-valor", type=float, default=0.5)
    p.add_argument("--max-grad", type=float, default=0.5)
    p.add_argument("--monte-carlo", action="store_true",
                   help="REINFORCE con línea base: lambda 1 y tramos hasta el final de la partida")
    return p.parse_args()


# ---------------------------------------------------------------------------
# Redes
# ---------------------------------------------------------------------------
class Normalizador(nn.Module):
    """Normalización de observaciones como la de ML-Agents (normalize: true):
    media y varianza acumuladas de todo lo visto, recorte a [-5, 5]."""

    def __init__(self, n_obs):
        super().__init__()
        self.register_buffer("media", torch.zeros(n_obs))
        self.register_buffer("var", torch.ones(n_obs))
        self.register_buffer("cuenta", torch.tensor(1e-4))

    def actualizar(self, x):
        x = torch.as_tensor(x, dtype=torch.float32)
        n = x.shape[0]
        media_lote, var_lote = x.mean(0), x.var(0, unbiased=False)
        total = self.cuenta + n
        delta = media_lote - self.media
        nueva_media = self.media + delta * n / total
        m2 = self.var * self.cuenta + var_lote * n + delta ** 2 * self.cuenta * n / total
        self.media.copy_(nueva_media)
        self.var.copy_(m2 / total)
        self.cuenta.copy_(total)

    def forward(self, x):
        return torch.clamp((x - self.media) / torch.sqrt(self.var + 1e-8), -5.0, 5.0)


def mlp(n_entrada, hidden, n_salida):
    return nn.Sequential(
        nn.Linear(n_entrada, hidden), nn.SiLU(),
        nn.Linear(hidden, hidden), nn.SiLU(),
        nn.Linear(hidden, n_salida),
    )


class ActorCritico(nn.Module):
    def __init__(self, n_obs, n_acc, hidden):
        super().__init__()
        self.norm = Normalizador(n_obs)
        self.actor = mlp(n_obs, hidden, n_acc)    # redes separadas, como PPO de ML-Agents
        self.critico = mlp(n_obs, hidden, 1)

    def logits(self, obs, validas):
        x = self.norm(obs)
        return self.actor(x).masked_fill(~validas, -1e8)

    def valor(self, obs):
        return self.critico(self.norm(obs)).squeeze(-1)


class PoliticaExportable(nn.Module):
    """Mismo formato que los .onnx de ML-Agents: entradas obs_0 y action_masks
    (1 = permitida); salidas discrete_actions (muestreada de la política) y
    deterministic_discrete_actions (la más probable)."""

    def __init__(self, modelo):
        super().__init__()
        self.norm, self.actor = modelo.norm, modelo.actor

    def forward(self, obs_0, action_masks):
        logits = self.actor(self.norm(obs_0))
        logits = torch.where(action_masks > 0.5, logits, torch.full_like(logits, -1e8))
        determinista = torch.argmax(logits, dim=1, keepdim=True)
        u = torch.rand_like(logits).clamp(1e-9, 1.0 - 1e-9)
        muestreada = torch.argmax(logits - torch.log(-torch.log(u)), dim=1, keepdim=True)  # Gumbel-max
        return muestreada, determinista


def exportar_onnx(modelo, ruta, n_obs, n_acc):
    pol = PoliticaExportable(modelo).eval()
    import inspect
    # Las versiones nuevas de PyTorch exportan por defecto con otro motor (dynamo);
    # se pide el clásico, que es el único que tiene la versión 2.2 del PC.
    extra = {"dynamo": False} if "dynamo" in inspect.signature(torch.onnx.export).parameters else {}
    torch.onnx.export(
        pol, (torch.zeros(1, n_obs), torch.ones(1, n_acc)), ruta,
        input_names=["obs_0", "action_masks"],
        output_names=["discrete_actions", "deterministic_discrete_actions"],
        dynamic_axes={"obs_0": {0: "batch"}, "action_masks": {0: "batch"},
                      "discrete_actions": {0: "batch"}, "deterministic_discrete_actions": {0: "batch"}},
        opset_version=15, **extra,
    )


# ---------------------------------------------------------------------------
# Entornos de Unity
# ---------------------------------------------------------------------------
def abrir_entornos(args):
    from mlagents_envs.environment import UnityEnvironment
    from mlagents_envs.side_channel.engine_configuration_channel import EngineConfigurationChannel
    from mlagents_envs.side_channel.stats_side_channel import StatsSideChannel
    entornos, stats = [], []
    for w in range(args.num_envs):
        motor, est = EngineConfigurationChannel(), StatsSideChannel()
        env = UnityEnvironment(file_name=args.env, worker_id=w, base_port=args.base_port,
                               seed=args.seed * 100 + w, no_graphics=True,
                               side_channels=[motor, est], timeout_wait=180)
        motor.set_configuration_parameters(time_scale=args.time_scale,
                                           capture_frame_rate=args.capture_frame_rate)
        env.reset()
        entornos.append(env)
        stats.append(est)
        print(f"Entorno {w} conectado (puerto {args.base_port + w})", flush=True)
    nombre = list(entornos[0].behavior_specs.keys())[0]
    spec = entornos[0].behavior_specs[nombre]
    n_obs = spec.observation_specs[0].shape[0]
    n_acc = spec.action_spec.discrete_branches[0]
    print(f"Comportamiento '{nombre}': {n_obs} observaciones, {n_acc} acciones", flush=True)
    return entornos, stats, nombre, n_obs, n_acc


def mascara_valida(paso_decision, n_acc):
    """True en las acciones POSIBLES (ML-Agents marca True las bloqueadas)."""
    if paso_decision.action_mask is None:
        return np.ones((len(paso_decision), n_acc), bool)
    return ~paso_decision.action_mask[0].astype(bool)


# ---------------------------------------------------------------------------
# Bucle principal
# ---------------------------------------------------------------------------
def main():
    args = leer_argumentos()
    if args.monte_carlo:
        args.lambd = 1.0           # retorno completo: sin mezclar estimaciones del crítico
        args.tramo = 10 ** 9       # los tramos solo se cierran al terminar la partida
        print("Modo REINFORCE con línea base (Monte Carlo): lambda 1, tramos = partidas completas", flush=True)
    from mlagents_envs.base_env import ActionTuple

    carpeta = os.path.join("results", args.run_id)
    carpeta_tb = os.path.join(carpeta, "AgenteRTS")
    if os.path.exists(carpeta) and not args.resume:
        if not args.force:
            sys.exit(f"Ya existe {carpeta}. Usa --resume para continuar, otro --run-id o --force para borrarlo.")
        shutil.rmtree(carpeta)
    os.makedirs(carpeta_tb, exist_ok=True)

    random.seed(args.seed)
    np.random.seed(args.seed)
    torch.manual_seed(args.seed)
    torch.set_num_threads(2)

    entornos, canales_stats, nombre, n_obs, n_acc = abrir_entornos(args)
    pool = ThreadPoolExecutor(max_workers=len(entornos))

    modelo = ActorCritico(n_obs, n_acc, args.hidden)
    optim = torch.optim.Adam(modelo.parameters(), lr=args.lr)
    pasos, actualizaciones = 0, 0

    if args.resume:
        puntos = sorted(glob.glob(os.path.join(carpeta, "a2c_*.pt")),
                        key=lambda r: int(os.path.basename(r)[4:-3]) if os.path.basename(r)[4:-3].isdigit() else -1)
        puntos = [r for r in puntos if os.path.basename(r)[4:-3].isdigit() and os.path.getsize(r) > 0]
        if puntos:
            estado = torch.load(puntos[-1], map_location="cpu", weights_only=False)  # archivo propio
            modelo.load_state_dict(estado["modelo"])
            optim.load_state_dict(estado["optim"])
            pasos, actualizaciones = estado["pasos"], estado["actualizaciones"]
            for k, v in estado.get("rng", {}).items():
                if k == "torch":
                    torch.set_rng_state(v)
                elif k == "numpy":
                    np.random.set_state(v)
                elif k == "python":
                    random.setstate(v)
            print(f"Reanudando desde {puntos[-1]} (paso {pasos})", flush=True)
        else:
            print("No hay puntos de control: empieza desde cero.", flush=True)

    writer = SummaryWriter(carpeta_tb, purge_step=pasos if pasos > 0 else None)
    with open(os.path.join(carpeta, "configuracion.txt"), "a", encoding="utf-8") as f:
        f.write(f"--- {time.strftime('%d/%m/%Y %H:%M')} (paso {pasos})\n")
        for k, v in sorted(vars(args).items()):
            f.write(f"{k}: {v}\n")

    # Programas lineales hasta 0, como learning_rate_schedule y beta_schedule de PPO
    def fraccion_restante():
        return max(0.0, 1.0 - pasos / args.pasos)

    # Por agente: decisiones de su tramo actual [obs, válidas, acción, recompensa]
    pendientes = defaultdict(list)          # clave (entorno, agent_id)
    tramos = []                             # tramos cerrados que esperan la actualización
    en_lote = 0
    recompensa_ep, pasos_ep = defaultdict(float), defaultdict(int)
    ep_recompensas, ep_longitudes = [], []
    reg = defaultdict(list)                 # pérdidas, entropía, valor...
    stats_acumuladas = defaultdict(list)

    def cerrar_tramo(clave, obs_siguiente, valida_sig, final):
        nonlocal en_lote
        pasos_tramo = pendientes.pop(clave, [])
        if pasos_tramo:
            tramos.append((pasos_tramo, obs_siguiente, final))
            en_lote += len(pasos_tramo)

    def actualizar():
        nonlocal tramos, en_lote, actualizaciones
        obs = np.concatenate([np.stack([p[0] for p in t[0]]) for t in tramos]).astype(np.float32)
        validas = np.concatenate([np.stack([p[1] for p in t[0]]) for t in tramos])
        acc = np.concatenate([np.array([p[2] for p in t[0]]) for t in tramos])
        modelo.norm.actualizar(obs)   # como ML-Agents: primero se actualiza la normalización

        with torch.no_grad():
            v_obs = modelo.valor(torch.from_numpy(obs)).numpy()
            sig = np.stack([t[1] for t in tramos]).astype(np.float32)
            v_sig = modelo.valor(torch.from_numpy(sig)).numpy()

        ventajas = np.zeros(len(obs), np.float32)
        i = 0
        for j, (pasos_tramo, _, final) in enumerate(tramos):
            n = len(pasos_tramo)
            r = np.array([p[3] for p in pasos_tramo], np.float32)
            v = v_obs[i:i + n]
            siguiente = 0.0 if final else v_sig[j]
            gae = 0.0
            for k in reversed(range(n)):
                v_next = siguiente if k == n - 1 else v[k + 1]
                delta = r[k] + args.gamma * v_next - v[k]
                gae = delta + args.gamma * args.lambd * gae
                ventajas[i + k] = gae
            i += n
        retornos = ventajas + v_obs
        ventajas_n = (ventajas - ventajas.mean()) / (ventajas.std() + 1e-10)

        o = torch.from_numpy(obs)
        logits = modelo.logits(o, torch.from_numpy(validas))
        logp_todas = torch.log_softmax(logits, dim=1)
        prob = logp_todas.exp()
        logp = logp_todas.gather(1, torch.from_numpy(acc).long().unsqueeze(1)).squeeze(1)
        entropia = -(prob * logp_todas).sum(1).mean()
        valor = modelo.valor(o)

        frac = fraccion_restante()
        lr, beta = max(args.lr * frac, 1e-10), max(args.beta * frac, 1e-5)
        for g in optim.param_groups:
            g["lr"] = lr
        perdida_politica = -(logp * torch.from_numpy(ventajas_n)).mean()
        perdida_valor = ((valor - torch.from_numpy(retornos)) ** 2).mean()
        perdida = perdida_politica + args.coef_valor * perdida_valor - beta * entropia
        optim.zero_grad()
        perdida.backward()
        nn.utils.clip_grad_norm_(modelo.parameters(), args.max_grad)
        optim.step()
        actualizaciones += 1

        reg["Losses/Policy Loss"].append(perdida_politica.item())
        reg["Losses/Value Loss"].append(perdida_valor.item())
        reg["Policy/Entropy"].append(entropia.item())
        reg["Policy/Extrinsic Value"].append(float(v_obs.mean()))
        reg["Policy/Learning Rate"].append(lr)
        reg["Policy/Beta"].append(beta)
        tramos, en_lote = [], 0

    def guardar_punto():
        ruta = os.path.join(carpeta, f"a2c_{pasos}.pt")
        torch.save({"modelo": modelo.state_dict(), "optim": optim.state_dict(), "pasos": pasos,
                    "actualizaciones": actualizaciones, "args": vars(args),
                    "rng": {"torch": torch.get_rng_state(), "numpy": np.random.get_state(),
                            "python": random.getstate()}}, ruta)
        exportar_onnx(modelo, os.path.join(carpeta_tb, f"AgenteRTS-{pasos}.onnx"), n_obs, n_acc)
        print(f"Punto de control guardado: {ruta}", flush=True)

    siguiente_resumen = (pasos // args.summary_freq + 1) * args.summary_freq
    siguiente_guardado = (pasos // args.guardar_cada + 1) * args.guardar_cada
    inicio = time.time()
    terminado = pasos >= args.pasos

    try:
        while not terminado:
            for e, env in enumerate(entornos):
                decision, terminal = env.get_steps(nombre)

                # 1) Partidas terminadas: el tramo se cierra (sin valor futuro si es final real)
                for k, aid in enumerate(terminal.agent_id):
                    clave = (e, int(aid))
                    r = float(terminal.reward[k])
                    recompensa_ep[clave] += r
                    if pendientes[clave]:
                        pendientes[clave][-1][3] += r
                        cerrar_tramo(clave, terminal.obs[0][k], None, final=not bool(terminal.interrupted[k]))
                    pendientes.pop(clave, None)
                    ep_recompensas.append(recompensa_ep.pop(clave, 0.0))
                    ep_longitudes.append(pasos_ep.pop(clave, 0))

                if len(decision) == 0:
                    continue

                # 2) Agentes que piden decisión: la recompensa es de su acción anterior
                obs = decision.obs[0].astype(np.float32)
                validas = mascara_valida(decision, n_acc)
                for k, aid in enumerate(decision.agent_id):
                    clave = (e, int(aid))
                    r = float(decision.reward[k])
                    recompensa_ep[clave] += r
                    if pendientes[clave]:
                        pendientes[clave][-1][3] += r
                        if len(pendientes[clave]) >= args.tramo:
                            cerrar_tramo(clave, obs[k], validas[k], final=False)

                with torch.no_grad():
                    logits = modelo.logits(torch.from_numpy(obs), torch.from_numpy(validas))
                    acciones = torch.distributions.Categorical(logits=logits).sample().numpy()
                for k, aid in enumerate(decision.agent_id):
                    clave = (e, int(aid))
                    pendientes[clave].append([obs[k].copy(), validas[k].copy(), int(acciones[k]), 0.0])
                    pasos_ep[clave] += 1
                env.set_actions(nombre, ActionTuple(discrete=acciones.reshape(-1, 1).astype(np.int32)))
                pasos += len(acciones)

            if en_lote >= args.lote:
                actualizar()

            list(pool.map(lambda en: en.step(), entornos))

            for canal in canales_stats:
                for clave_s, valores in canal.get_and_reset_stats().items():
                    stats_acumuladas[clave_s].extend(v for v, _ in valores)

            if pasos >= siguiente_resumen:
                siguiente_resumen += args.summary_freq
                media = lambda x: float(np.mean(x)) if x else float("nan")
                writer.add_scalar("Environment/Cumulative Reward", media(ep_recompensas), pasos)
                writer.add_scalar("Environment/Episode Length", media(ep_longitudes), pasos)
                for clave_s, vals in list(reg.items()) + list(stats_acumuladas.items()):
                    if vals:
                        writer.add_scalar(clave_s, float(np.mean(vals)), pasos)
                writer.flush()
                vic = media(stats_acumuladas.get("Juego/TasaVictoria", []))
                print(f"[INFO] AgenteRTS. Step: {pasos}. Time Elapsed: {time.time() - inicio:.1f} s. "
                      f"Mean Reward: {media(ep_recompensas):.3f}. Victorias: {vic:.0%}. "
                      f"Partidas: {len(ep_recompensas)}. Actualizaciones: {actualizaciones}. "
                      f"Entropía: {media(reg.get('Policy/Entropy', [])):.2f}.", flush=True)
                ep_recompensas, ep_longitudes = [], []
                reg.clear()
                stats_acumuladas.clear()

            if pasos >= siguiente_guardado:
                siguiente_guardado += args.guardar_cada
                guardar_punto()

            terminado = pasos >= args.pasos

    except KeyboardInterrupt:
        print("Interrumpido por el usuario: guardando punto de control...", flush=True)
    finally:
        guardar_punto()
        ruta_final = os.path.join(carpeta, "AgenteRTS.onnx")
        exportar_onnx(modelo, ruta_final, n_obs, n_acc)
        torch.save(modelo.state_dict(), os.path.join(carpeta, "a2c_final.pt"))
        writer.close()
        print(f"Modelo exportado en {ruta_final} (paso {pasos}, {actualizaciones} actualizaciones)", flush=True)
        for env in entornos:
            env.close()
        pool.shutdown()


if __name__ == "__main__":
    main()
