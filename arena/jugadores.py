"""
JUGADORES DE LA ARENA
=====================
Cada jugador recibe, para un lote de agentes que piden decisión a la vez,
  obs     : array (n, 22) con las observaciones de EntornoRL
  validas : array (n, 20) de bool, True en las acciones POSIBLES (máscara)
y devuelve un array (n,) con la acción elegida para cada uno.

Tipos:
  ppo        Modelo .onnx exportado por ML-Agents (PPO o SAC). Se ejecuta con
             onnxruntime. Por defecto muestrea de la política (estocástica),
             igual que en la evaluación formal de PPO; con determinista=True
             elige siempre la acción más probable.
  dqn        Red Q guardada por los scripts DQN_*.py (state_dict de PyTorch).
             Elige la acción de mayor valor entre las válidas, con un epsilon
             de acciones al azar (0,05 por defecto, el protocolo de evaluación).
  aleatorio  Elige al azar entre las acciones válidas (referencia mínima).
  ia         No es un jugador de Python: ese bando lo controla la IA
             programada dentro de Unity (IAEnemiga).
"""
import numpy as np


class Jugador:
    tipo = "base"

    def __init__(self, nombre, semilla=0):
        self.nombre = nombre
        self.rng = np.random.default_rng(semilla)

    def elegir(self, obs, validas):
        raise NotImplementedError

    def _azar_valida(self, fila_validas):
        opciones = np.flatnonzero(fila_validas)
        if len(opciones) == 0:
            return 0  # NoHacerNada
        return int(self.rng.choice(opciones))

    def _corregir(self, acciones, validas):
        """Red de seguridad: si una acción elegida no es válida, otra al azar."""
        for k in range(len(acciones)):
            if not validas[k, acciones[k]]:
                acciones[k] = self._azar_valida(validas[k])
        return acciones


class JugadorAleatorio(Jugador):
    tipo = "aleatorio"

    def elegir(self, obs, validas):
        return np.array([self._azar_valida(v) for v in validas], dtype=np.int64)


class JugadorONNX(Jugador):
    """Modelos exportados por ML-Agents (entrada obs_0 y action_masks)."""
    tipo = "ppo"

    def __init__(self, nombre, ruta, determinista=False, semilla=0):
        super().__init__(nombre, semilla)
        import onnxruntime as ort
        opciones = ort.SessionOptions()
        opciones.intra_op_num_threads = 1
        self.sesion = ort.InferenceSession(ruta, sess_options=opciones,
                                           providers=["CPUExecutionProvider"])
        entradas = [i.name for i in self.sesion.get_inputs()]
        salidas = [o.name for o in self.sesion.get_outputs()]
        self.entrada_obs = next(n for n in entradas if n.startswith("obs"))
        self.entrada_mascara = next((n for n in entradas if "mask" in n), None)

        preferida = "deterministic_discrete_actions" if determinista else "discrete_actions"
        if preferida not in salidas:
            preferida = "discrete_actions"
        if preferida not in salidas:
            raise ValueError(f"{ruta}: el modelo no tiene salida de acciones discretas ({salidas})")
        self.salida = preferida

    def elegir(self, obs, validas):
        entradas = {self.entrada_obs: obs.astype(np.float32)}
        if self.entrada_mascara is not None:
            # En el modelo de ML-Agents, 1 = acción permitida
            entradas[self.entrada_mascara] = validas.astype(np.float32)
        acciones = self.sesion.run([self.salida], entradas)[0]
        acciones = np.asarray(acciones).reshape(len(obs), -1)[:, 0].astype(np.int64)
        return self._corregir(acciones, validas)


class JugadorDQN(Jugador):
    """Red Q de los scripts DQN (22 -> 128 -> 128 -> 20, ReLU)."""
    tipo = "dqn"

    def __init__(self, nombre, ruta, epsilon=0.05, hidden=128, semilla=0):
        super().__init__(nombre, semilla)
        import torch
        import torch.nn as nn
        self.torch = torch
        estado = torch.load(ruta, map_location="cpu")
        n_obs = estado["red.0.weight"].shape[1]
        n_acc = estado["red.4.weight"].shape[0]

        class RedQ(nn.Module):
            def __init__(self):
                super().__init__()
                self.red = nn.Sequential(
                    nn.Linear(n_obs, hidden), nn.ReLU(),
                    nn.Linear(hidden, hidden), nn.ReLU(),
                    nn.Linear(hidden, n_acc),
                )

            def forward(self, x):
                return self.red(x)

        self.red = RedQ()
        self.red.load_state_dict(estado)
        self.red.eval()
        self.epsilon = epsilon

    def elegir(self, obs, validas):
        with self.torch.no_grad():
            q = self.red(self.torch.from_numpy(obs.astype(np.float32))).numpy()
        q[~validas] = -np.inf
        acciones = q.argmax(axis=1).astype(np.int64)
        for k in range(len(acciones)):
            if self.rng.random() < self.epsilon:
                acciones[k] = self._azar_valida(validas[k])
        return self._corregir(acciones, validas)


def crear_jugador(datos, carpeta_base=".", semilla=0):
    """Crea el jugador a partir de una entrada del archivo de participantes.
    Devuelve None para los bandos de la IA programada (los controla Unity)."""
    import os
    tipo = datos["tipo"].lower()
    nombre = datos["nombre"]
    ruta = datos.get("modelo")
    if ruta and not os.path.isabs(ruta):
        ruta = os.path.join(carpeta_base, ruta)

    if tipo == "ia":
        return None
    if tipo == "aleatorio":
        return JugadorAleatorio(nombre, semilla)
    if tipo in ("ppo", "sac", "onnx"):
        return JugadorONNX(nombre, ruta, determinista=datos.get("determinista", False), semilla=semilla)
    if tipo in ("dqn", "ddqn", "ndqn"):
        return JugadorDQN(nombre, ruta, epsilon=datos.get("epsilon", 0.05),
                          hidden=datos.get("hidden", 128), semilla=semilla)
    raise ValueError(f"Tipo de jugador desconocido: {tipo} ({nombre})")
